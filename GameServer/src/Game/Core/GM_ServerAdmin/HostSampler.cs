using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Game.Core.GM_ServerAdmin
{
    internal static class HostSampler
    {
        private static readonly object Sync = new();
        private static Task<HostMetrics> pending;

        public static Task<HostMetrics> Sample()
        {
            lock (Sync)
                return pending is { IsCompleted: false } ? pending : pending = Task.Run(Measure);
        }

        private static async Task<HostMetrics> Measure()
        {
            double? cpu = null;
            long? used = null, total = null, diskUsed = null, diskTotal = null, rx = null, tx = null, drops = null;
            var first = Cpu();
            var network = Network();
            var timer = Stopwatch.StartNew();
            await Task.Delay(350);
            var second = Cpu();
            if (first.HasValue && second.HasValue && second.Value.total > first.Value.total)
                cpu = Math.Clamp(100d * (1d - (double)(second.Value.idle - first.Value.idle) /
                    (second.Value.total - first.Value.total)), 0, 100);

            var after = Network();
            if (network.HasValue && after.HasValue && network.Value.id == after.Value.id)
            {
                var seconds = timer.Elapsed.TotalSeconds;
                rx = (long)(Math.Max(0, after.Value.rx - network.Value.rx) / seconds);
                tx = (long)(Math.Max(0, after.Value.tx - network.Value.tx) / seconds);
                drops = after.Value.drops;
            }
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var memory = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
                    if (GlobalMemoryStatusEx(ref memory))
                    {
                        total = memory.Total;
                        used = total - memory.Available;
                    }
                }
                else if (OperatingSystem.IsLinux())
                {
                    var lines = File.ReadAllLines("/proc/meminfo");
                    long Bytes(string name) => long.Parse(lines.First(x => x.StartsWith(name, StringComparison.Ordinal))
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;
                    var size = Bytes("MemTotal:");
                    used = size - Bytes("MemAvailable:");
                    total = size;
                }
            }
            catch (Exception e) { Trace.TraceWarning(e.Message); }
            try
            {
                var disk = DriveInfo.GetDrives().Where(d => AppContext.BaseDirectory.StartsWith(d.Name,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    .OrderByDescending(d => d.Name.Length).First();
                diskTotal = disk.TotalSize;
                diskUsed = diskTotal - disk.TotalFreeSpace;
            }
            catch (Exception e) { Trace.TraceWarning(e.Message); }
            return new(cpu, used, total, diskUsed, diskTotal, rx, tx, drops);
        }

        private static (long idle, long total)? Cpu()
        {
            try
            {
                if (OperatingSystem.IsWindows() && GetSystemTimes(out long idle, out long kernel, out long user))
                    return (idle, kernel + user);
                if (OperatingSystem.IsLinux())
                {
                    var values = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Skip(1).Take(8).Select(long.Parse).ToArray();
                    return (values[3] + values[4], values.Sum());
                }
            }
            catch (Exception e) { Trace.TraceWarning(e.Message); }
            return null;
        }

        private static (string id, long rx, long tx, long? drops)? Network()
        {
            try
            {
                var nic = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
                    .ThenByDescending(n => n.Speed).FirstOrDefault();
                if (nic == null) return null;
                var data = nic.GetIPStatistics();
                long? dropped = null;
                try
                {
                    if (OperatingSystem.IsLinux())
                    {
                        string root = $"/sys/class/net/{nic.Name}/statistics/";
                        dropped = long.Parse(File.ReadAllText(root + "rx_dropped")) + long.Parse(File.ReadAllText(root + "tx_dropped"));
                    }
                    else dropped = data.IncomingPacketsDiscarded + data.OutgoingPacketsDiscarded;
                }
                catch (Exception e) { Trace.TraceWarning(e.Message); }
                return (nic.Id, data.BytesReceived, data.BytesSent, dropped);
            }
            catch (Exception e) { Trace.TraceWarning(e.Message); }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Memory
        {
            public uint Size, Load;
            public long Total, Available, Page, FreePage, Virtual, FreeVirtual, Extended;
        }
        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref Memory memory);
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    }
}
