using System;
using System.Text;

namespace Game.Core.GM_ServerAdmin
{
    internal sealed record ServerSettings(int ServerId, int OperationStatus, string MaintenanceNotice,
        long? MaintenanceEndTime, long UpdateTime);

    internal sealed record StatusCommand(int ServerId, int Status, string Notice, long EndTime)
    {
        public string Payload => FormattableString.Invariant(
            $"{ServerId}\n{Status}\n{Convert.ToBase64String(Encoding.UTF8.GetBytes(Notice))}\n{EndTime}");
    }

    internal sealed record HostMetrics(double? CpuUsage, long? MemoryUsed, long? MemoryTotal,
        long? DiskUsed, long? DiskTotal, long? NetworkReceiveRate, long? NetworkSendRate, long? PacketsDropped);
}
