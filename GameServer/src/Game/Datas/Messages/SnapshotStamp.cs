using System.Collections.Generic;

namespace Game.Datas.Messages
{
    // Cache validation only. Zero means no baseline. Preserve order, including repeated task IDs.
    internal static class SnapshotStamp
    {
        // FNV-1a over little-endian 64-bit values. Both endpoints use the same field order.
        private const long Offset = unchecked((long)14695981039346656037UL);
        private static long Add(long stamp, long value)
        {
            for (int i = 0; i < 8; i++)
            {
                stamp = unchecked((stamp ^ (value & 255)) * 1099511628211L);
                value >>= 8;
            }
            return stamp;
        }

        private static long Finish(long stamp) => stamp == 0 ? 1 : stamp;

        internal static long FullTasks(IEnumerable<(int category, long period, long cycle, int day,
            int id, long target, long progress, int state)> rows)
        {
            long stamp = Offset;
            foreach (var row in rows)
            {
                stamp = Add(Add(Add(Add(stamp, row.category), row.period), row.cycle), row.day);
                stamp = Add(Add(Add(Add(stamp, row.id), row.target), row.progress), row.state);
            }
            return Finish(stamp);
        }

        internal static long Tasks(IEnumerable<(long period, long cycle, int day, int id, long progress, int state)> rows)
        {
            long stamp = Offset;
            foreach (var row in rows)
            {
                stamp = Add(Add(Add(stamp, row.period), row.cycle), row.day);
                stamp = Add(Add(Add(stamp, row.id), row.progress), row.state);
            }
            return Finish(stamp);
        }

        internal static long Gems(IEnumerable<(long uid, int item, int affix, int type, int rarity, bool used)> rows)
        {
            long stamp = Offset;
            foreach (var row in rows)
            {
                stamp = Add(Add(Add(stamp, row.uid), row.item), row.affix);
                stamp = Add(Add(Add(stamp, row.type), row.rarity), row.used ? 1 : 0);
            }
            return Finish(stamp);
        }
    }
}
