using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Configuration;

namespace Game.Core.Db
{
    public sealed class RedisService
    {
        public static RedisService Instance { get; } = new();
        private ConnectionStringSettings redisIpAddr;
        private ConnectionStringSettings redisPort;
        private readonly object connectionLock = new();
        private ConnectionMultiplexer connection;

        public void Init()
        {
            redisIpAddr = ConfigurationManager.ConnectionStrings["redisIpAddr"];
            redisPort = ConfigurationManager.ConnectionStrings["redisPort"];
        }

        private ConnectionMultiplexer GetConnection()
        {
            if (connection != null) return connection;
            lock (connectionLock)
            {
                if (connection != null) return connection;
                if (redisIpAddr == null || redisPort == null) Init();
                if (redisIpAddr == null || redisPort == null)
                    throw new InvalidOperationException("Redis connection settings are missing.");
                connection = ConnectionMultiplexer.Connect(new ConfigurationOptions
                {
                    EndPoints = { { redisIpAddr.ConnectionString, int.Parse(redisPort.ConnectionString) } },
                    AbortOnConnectFail = false,
                    ConnectRetry = 1,
                    ConnectTimeout = 1000,
                    BacklogPolicy = BacklogPolicy.FailFast
                });
                return connection;
            }
        }

        private IDatabase GetDatabase(int database) => GetConnection().GetDatabase(database);
        public IDatabase GetAuthDatabase() => GetDatabase(4);
        internal IDatabase GetRankDatabase() => GetDatabase(3);
        public ISubscriber GetSubscriber() => GetConnection().GetSubscriber();

        public void Shutdown()
        {
            lock (connectionLock)
            {
                connection?.Close();
                connection?.Dispose();
                connection = null;
            }
        }

        public void SortedSetAdd(string name, string key, double value, int database = 3) =>
            GetDatabase(database).SortedSetAdd(name, key, value);

        public void SortedSetReplace(string name, IReadOnlyCollection<SortedSetEntry> entries, int database = 3)
        {
            IDatabase db = GetDatabase(database);
            if (entries.Count == 0)
            {
                db.KeyDelete(name);
                return;
            }

            // Build under an isolated key, then swap it into place so readers never
            // observe a partially rebuilt leaderboard.
            string temporaryName = $"{name}:rebuild:{Guid.NewGuid():N}";
            try
            {
                db.SortedSetAdd(temporaryName, new List<SortedSetEntry>(entries).ToArray());
                db.KeyRename(temporaryName, name, When.Always);
            }
            finally
            {
                db.KeyDelete(temporaryName);
            }
        }

        public SortedSetEntry[] SortedSetRangeByRankWithScores(string rankName, int limit,
            Order order = Order.Descending, int database = 3)
        {
            if (limit <= 0) return Array.Empty<SortedSetEntry>();
            return GetDatabase(database).SortedSetRangeByRankWithScores(rankName, 0, limit - 1, order);
        }

        public long SortedSetLength(string rankName, int database = 3) =>
            GetDatabase(database).SortedSetLength(rankName);

        public long? SortedSetRank(string rankName, string key, Order order = Order.Ascending, int database = 3) =>
            GetDatabase(database).SortedSetRank(rankName, key, order);
    }
}
