using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Framework.Core.Net;
using Game.Core.Db;
using SqlSugar;

namespace Game.Core.GM_ServerAdmin
{
    internal sealed class GM_ServerAdminMgr
    {
        public static GM_ServerAdminMgr Instance { get; } = new();
        private readonly SemaphoreSlim writes = new(1, 1);
        private readonly HttpAdminAuth auth = HttpAdminAuth.Instance;
        private volatile ServerSettings current;
        public ServerSettings Current => current;
        public bool Maintenance => current?.OperationStatus == 2;
        public int OnlinePlayers => SessionMgr.Instance.OnlinePlayerCount;

        public void Init(int serverId)
        {
            if (serverId <= 0) throw new ArgumentOutOfRangeException(nameof(serverId));
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            db.Ado.ExecuteCommand("INSERT INTO server_status(server_id, operation_status) VALUES (@id,1) ON DUPLICATE KEY UPDATE server_id=server_id",
                new { id = serverId });
            current = Read(db, serverId);
        }

        public bool VerifyGet(int serverId, long timestamp, string nonce, string signature) =>
            auth.Verify("GetServerStatus", serverId.ToString(System.Globalization.CultureInfo.InvariantCulture), timestamp, nonce, signature);

        public bool VerifySet(StatusCommand command, long timestamp, string nonce, string signature) =>
            auth.Verify("SetServerStatus", command.Payload, timestamp, nonce, signature);

        public long CountPlayers()
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return Convert.ToInt64(db.Ado.GetScalar("SELECT COUNT(*) FROM player"));
        }

        private static ServerSettings Read(SqlSugarClient db, int id)
        {
            var row = db.Ado.SqlQuery<Game.Datas.DBEntities.Server_status>(
                "SELECT * FROM server_status WHERE server_id=@id", new { id }).Single();
            if (row.operation_status is not (1 or 2)) throw new InvalidOperationException("Upgrade server_status before starting.");
            static long Unix(DateTime time) => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeSeconds();
            return new(id, row.operation_status, row.maintenance_notice,
                row.maintenance_end_time is DateTime end ? Unix(end) : null,
                Convert.ToInt64(db.Ado.GetScalar("SELECT UNIX_TIMESTAMP(update_time) FROM server_status WHERE server_id=@id", new { id })));
        }

        public async Task<ServerSettings> ChangeAsync(StatusCommand command)
        {
            await writes.WaitAsync();
            try
            {
                var updated = await Task.Run(() => Save(command));
                await ApplyCommittedAsync(updated);
                return updated;
            }
            finally { writes.Release(); }
        }

        internal async Task ApplyCommittedAsync(ServerSettings updated)
        {
            var sessions = SessionMgr.Instance;
            // Close the login gate before collecting sessions. Never wait for network I/O under BindingSync.
            lock (sessions.BindingSync) current = updated;
            if (updated.OperationStatus == 2)
                await sessions.KickAllTcpPlayersAsync();
        }

        private static ServerSettings Save(StatusCommand command)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            db.Ado.BeginTran();
            try
            {
                db.Ado.ExecuteCommand(@"UPDATE server_status SET operation_status=@status, maintenance_notice=@notice,
                    maintenance_end_time=@endUtc WHERE server_id=@id", new
                {
                    id = command.ServerId, status = command.Status,
                    notice = command.Notice.Length == 0 ? null : command.Notice,
                    endUtc = command.EndTime == 0 ? (DateTime?)null : DateTimeOffset.FromUnixTimeSeconds(command.EndTime).UtcDateTime
                });
                var updated = Read(db, command.ServerId);
                db.Ado.CommitTran();
                return updated;
            }
            catch
            {
                db.Ado.RollbackTran();
                throw;
            }
        }
    }
}
