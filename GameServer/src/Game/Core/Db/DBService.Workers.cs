using System;
using System.Configuration;
using System.Data;
using System.Diagnostics;
using System.Threading;
using MySqlConnector;
using SqlSugar;

namespace Game.Core.Db;

partial class DBService
{
    [ThreadStatic] private static WorkerSession worker;

    internal Func<IDisposable> ConfigureWorkers()
    {
        string value = ConfigurationManager.AppSettings["WorkerDatabaseConnectionLimit"];
        if (value == null) return null;
        if (!int.TryParse(value, out int limit) || limit < 0)
            throw new ConfigurationErrorsException("Invalid WorkerDatabaseConnectionLimit.");
        if (limit == 0) return null;
        return WorkerFactory(ConfigurationManager.ConnectionStrings["connGameDataStr"].ConnectionString, limit);
    }

    internal Func<IDisposable> WorkerFactory(string connectionString, int limit)
    {
        var settings = new MySqlConnectionStringBuilder(connectionString);
        if (!settings.Pooling || limit < 1 || limit >= settings.MaximumPoolSize)
            throw new ConfigurationErrorsException("WorkerDatabaseConnectionLimit requires pooling and must leave spare connections.");
        int available = limit;
        return () =>
        {
            if (worker != null) throw new InvalidOperationException("Worker scope already active.");
            if (Interlocked.Decrement(ref available) < 0)
            {
                Interlocked.Increment(ref available);
                return null;
            }
            return worker = new WorkerSession(this, connectionString, () => Interlocked.Increment(ref available));
        };
    }

    // Only synchronous, lexically scoped callers may retain a worker client.
    internal GameLease RentGame()
    {
        if (worker?.Owner == this && !worker.Busy) return worker.Rent();
        return new GameLease(GetGameInstance(), null);
    }

    internal readonly ref struct GameLease
    {
        private readonly WorkerSession session;
        internal SqlSugarClient Client { get; }
        internal GameLease(SqlSugarClient client, WorkerSession session)
        {
            Client = client;
            this.session = session;
        }

        public void Dispose()
        {
            if (session == null) Client.Dispose();
            else session.Release();
        }
    }

    internal sealed class WorkerSession : IDisposable
    {
        internal readonly DBService Owner;
        private readonly string connectionString;
        private readonly Action releaseSlot;
        private SqlSugarClient client;
        internal bool Busy { get; private set; }

        internal WorkerSession(DBService owner, string connectionString, Action releaseSlot)
        {
            Owner = owner;
            this.connectionString = connectionString;
            this.releaseSlot = releaseSlot;
        }

        internal GameLease Rent()
        {
            if (client != null)
            {
                // Reset before handing a session to a different player. Never retry business SQL.
                var timing = Owner.Timings;
                long start = timing == null ? 0 : Stopwatch.GetTimestamp();
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Owner.commandTimeoutSeconds));
                    var connection = (MySqlConnection)client.Ado.Connection;
                    connection.ResetConnectionAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is MySqlException or InvalidOperationException or OperationCanceledException
                    or System.IO.IOException or System.Net.Sockets.SocketException)
                {
                    Discard();
                }
                finally { timing?.RecordReset(start); }
            }
            client ??= Owner.CreateClient(connectionString, autoClose: false);
            Busy = true;
            return new GameLease(client, this);
        }

        internal void Release()
        {
            try
            {
                if (client.Ado.Transaction != null || client.Ado.Connection.State != ConnectionState.Open)
                    Discard();
                else
                    DatabaseTimings.DetachRequest(client);
            }
            finally { Busy = false; }
        }

        private void Discard()
        {
            var old = client;
            client = null;
            if (old == null) return;
            DatabaseTimings.DetachRequest(old);
            try
            {
                if (old.Ado.Transaction != null) old.Ado.RollbackTran();
            }
            finally { old.Dispose(); }
        }

        public void Dispose()
        {
            if (worker != this) return;
            worker = null;
            try { Discard(); }
            finally { releaseSlot(); }
        }
    }
}
