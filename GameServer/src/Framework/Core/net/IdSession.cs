using DotNetty.Buffers;
using DotNetty.Codecs.Http.WebSockets;
using DotNetty.Transport.Channels;
using System.Net;

namespace Framework.Core.Net {
    public class IdSession {

        public IChannel client = null;
        private long lastValidActivity = System.Diagnostics.Stopwatch.GetTimestamp();
        internal long LastValidActivityTimestamp => System.Threading.Interlocked.Read(ref lastValidActivity);
        public void MarkValidActivity() => System.Threading.Interlocked.Exchange(
            ref lastValidActivity, System.Diagnostics.Stopwatch.GetTimestamp());
        public double IdleSeconds => (System.Diagnostics.Stopwatch.GetTimestamp() -
            LastValidActivityTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
        public bool IsIdle(System.TimeSpan timeout) => IdleSeconds >= timeout.TotalSeconds;
        
        public long distributeKey = 0; //  �̳߳طַ���������, ÿ��IdSession����ӦΨһ�ı��; 

        public long playerId = 0; // ��Ҷ�Ӧ����ϷID��;

        public long accountId = 0; // ��Ҷ�Ӧ���˺�ID;

        public string authSessionId = null;

        public long accountIdAndJob = 0; // ���Id��ְҵ����Ӧ��key;

        public bool isWebSocket = false; // ��ǰ��session��WebSocket����TcpSocket;

        public int logicServerId = -1; // ��ǰ��ҷ����logicServerId;

        public short machineId = -1; // ����ģʽ��ʹ�ã�Ҫת����GameServer����Id

        public string GetIp() {
            return ((IPEndPoint)this.client.RemoteAddress).Address.ToString().Substring(7);
        }

        public string GetRemoteAddress()
        {
            return (this.client.RemoteAddress.ToString());
        }

        public void Send(byte[] data) => Send(data, 0, data?.Length ?? 0);

        public void Send(byte[] data, int offset, int count)
        {
            IChannel channel = client;
            if (channel == null) return;
            MessageTrafficLogger.Sent(this, data, offset, count);
            // Borrowed input (including a received frame) may be reused immediately.
            IByteBuffer buffer = channel.Allocator.Buffer(count, count);
            try
            {
                buffer.WriteBytes(data, offset, count);
            }
            catch
            {
                buffer.Release();
                throw;
            }
            WriteFrame(channel, buffer);
        }

        // Only for fresh, exclusively owned packets. Never mutate after submission.
        internal void SendOwned(byte[] packet)
        {
            IChannel channel = client;
            if (channel == null) return;
            MessageTrafficLogger.Sent(this, packet, 0, packet.Length);
            WriteFrame(channel, Unpooled.WrappedBuffer(packet));
        }

        private void WriteFrame(IChannel channel, IByteBuffer buffer)
        {
            try
            {
                object frame = isWebSocket ? new BinaryWebSocketFrame(buffer) : buffer;
                _ = channel.WriteAndFlushAsync(frame);
            }
            catch
            {
                buffer.Release();
                throw;
            }
        }
    }
}
