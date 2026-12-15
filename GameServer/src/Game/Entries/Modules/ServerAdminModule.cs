using System;
using System.Text.Json;
using System.Threading.Tasks;
using Game.Core.GM_ServerAdmin;
using Game.Datas.Messages;

namespace Game.Entries.Modules
{
    public sealed class ServerAdminModule
    {
        public static ServerAdminModule Instance { get; } = new();
        private readonly GM_ServerAdminMgr manager = GM_ServerAdminMgr.Instance;
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        public void Init(int serverId) => manager.Init(serverId);

        public async Task<string> HandlerGetServerStatus(ReqGetServerStatus request)
        {
            if (request == null) return Error("invalid");
            if (!manager.VerifyGet(request.serverId, request.timestamp, request.nonce, request.signature))
                return Error("unauthorized");
            if (request.serverId != manager.Current.ServerId) return Error("wrongServer");
            try
            {
                var metrics = await HostSampler.Sample();
                var total = await Task.Run(manager.CountPlayers);
                return Reply(manager.Current, metrics, manager.OnlinePlayers, total);
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "GetServerStatus failed");
                return Error("unavailable");
            }
        }

        public async Task<string> HandlerSetServerStatus(ReqSetServerStatus request)
        {
            if (request == null) return Error("invalid");
            var command = new StatusCommand(request.serverId, request.operationStatus,
                request.maintenanceNotice ?? "", request.maintenanceEndTime);
            if (!manager.VerifySet(command, request.timestamp, request.nonce, request.signature))
                return Error("unauthorized");
            if (command.ServerId != manager.Current.ServerId) return Error("wrongServer");
            if (command.Status is not (1 or 2) || command.Notice.Length > 500 ||
                command.EndTime is < 0 or > 253402300799)
                return Error("invalid");
            if (command.Status == 1) command = command with { Notice = "", EndTime = 0 };
            try
            {
                var updated = await Task.Run(() => manager.Change(command));
                return Reply(updated, null, null, null);
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "SetServerStatus failed");
                return Error("unavailable");
            }
        }

        private static string Error(string error) => JsonSerializer.Serialize(new { error });
        private static string Reply(ServerSettings state, HostMetrics metrics, int? onlinePlayerCount, long? totalPlayerCount) =>
            JsonSerializer.Serialize(new
            {
                state.ServerId, state.OperationStatus, state.MaintenanceNotice, state.MaintenanceEndTime,
                state.UpdateTime, cpuUsage = metrics?.CpuUsage, memoryUsed = metrics?.MemoryUsed,
                memoryTotal = metrics?.MemoryTotal, diskUsed = metrics?.DiskUsed, diskTotal = metrics?.DiskTotal,
                networkReceiveRate = metrics?.NetworkReceiveRate, networkSendRate = metrics?.NetworkSendRate,
                packetsDropped = metrics?.PacketsDropped, onlinePlayerCount, totalPlayerCount
            }, Json);
    }
}
