using DotNetty.Buffers;
using DotNetty.Transport.Channels;
using System;
using System.IO;
using System.Text;

namespace Framework.Core.Net{

    public class TcpSocketServerHandler : SimpleChannelInboundHandler<IByteBuffer> {

        private NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private bool isGateway = false;

        public TcpSocketServerHandler(bool isGateway = false) : base() {
            this.isGateway = isGateway;
        }

        public override void ChannelActive(IChannelHandlerContext context) { // 连接进来的
            IChannel channel = context.Channel;

            IdSession s = SessionMgr.Instance.CreateIdSession(channel);

            // MessageDispatcher.Instance.OnClientEnter(s);
            if (this.isGateway) {
                MessageDispatcher.Instance.OnClientEnterToGateway(s, false);
            }
            else {
                MessageDispatcher.Instance.OnClientEnter(s, false);
            }
        }

        // SimpleChannelInboundHandler releases the frame even when dispatch throws.
        protected override void ChannelRead0(IChannelHandlerContext context, IByteBuffer msg)
        {
            Dispatch(SessionMgr.Instance.GetSessionBy(context.Channel), msg, isGateway);
        }

        internal static ArraySegment<byte> ReadableSegment(IByteBuffer msg)
        {
            if (msg.HasArray)
                return new ArraySegment<byte>(msg.Array, msg.ArrayOffset + msg.ReaderIndex, msg.ReadableBytes);
            var bytes = new byte[msg.ReadableBytes];
            msg.GetBytes(msg.ReaderIndex, bytes);
            return new ArraySegment<byte>(bytes);
        }

        internal static void Dispatch(IdSession session, IByteBuffer msg, bool gateway)
        {
            var data = ReadableSegment(msg);
            MessageTrafficLogger.Received(session, data.Array, data.Offset, data.Count);
            if (gateway)
                MessageDispatcher.Instance.OnClientMsgToGateway(session, data.Array, data.Offset, data.Count);
            else
                MessageDispatcher.Instance.OnClientMsg(session, data.Array, data.Offset, data.Count);
        }

        public override void ChannelReadComplete(IChannelHandlerContext context) => context.Flush(); // 数据读取完的一个处理

        public override void ChannelInactive(IChannelHandlerContext context) { // 关闭
            IChannel channel = context.Channel;
            IdSession s = SessionMgr.Instance.GetSessionBy(channel);
            // MessageDispatcher.Instance.OnClientExit(s);
            if (this.isGateway) {
                MessageDispatcher.Instance.OnClientExitFromGateway(s);
            }
            else {
                MessageDispatcher.Instance.OnClientExit(s);
            }
            channel.DisconnectAsync();
        }

        public override void ExceptionCaught(IChannelHandlerContext context, Exception e) { // 有异常的时候
            IChannel channel = context.Channel;
            if (channel.Active || channel.Open) {
                context.CloseAsync();
            }

            if (!(e is IOException))
            {
                this.logger.Debug("remote:" + channel.RemoteAddress, e.Message);
            }
        }
    }

}
