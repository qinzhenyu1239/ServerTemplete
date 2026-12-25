using System;
using System.Diagnostics;
using System.Threading;

namespace Framework.Core.task
{
    public abstract class AbstractDistributeTask
    {
        public long distributeKey;
        private long startMillis;
        private long endMillis;
        private long queuedTimestamp;
        internal string OperationName { get; set; }

        public abstract void DoAction();

        public string getName() => GetType().Name;
        public long getStartMillis() => startMillis;
        public long getEndMillis() => endMillis;

        internal void MarkQueued() => Volatile.Write(ref queuedTimestamp, Stopwatch.GetTimestamp());
        internal long QueuedTimestamp => Volatile.Read(ref queuedTimestamp);

        internal double GetQueueWaitMilliseconds(long startedAt) =>
            Stopwatch.GetElapsedTime(Volatile.Read(ref queuedTimestamp), startedAt).TotalMilliseconds;

        public void markStartMillis() => startMillis = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public void markEndMillis() => endMillis = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }
}
