using DotNetty.Transport.Channels;
using Framework.Core.Net;
using Framework.Core.Serializer;
using System;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Framework.Core.task {
    public class MessageTask : AbstractDistributeTask
    {
        internal static Func<string, IDisposable> BeginDatabaseTiming { get; set; }
        internal static Func<IDisposable> BeginRequest { get; set; }
        /** io session context */
        private IdSession session;
        /** message controller */
        private object handler;
        /** target method of the controller */
        private MethodInfo method;
        /**arguments passed to the method */
        private object[] @params;
        private long routeTag;
        private long requestId;
        private bool requireActiveConnection;



        private static NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        public static MessageTask Create(long distributeKey, object handler, MethodInfo method, object[] @params, IdSession s,
            long routeTag, long requestId, bool requireActiveConnection = false) {
            MessageTask t = new MessageTask();
            t.distributeKey = distributeKey;

            t.handler = handler;
            t.method = method;
            t.@params = @params;
            t.session = s;
            t.routeTag = routeTag;
            t.requestId = requestId;
            t.requireActiveConnection = requireActiveConnection;
            t.OperationName = method?.Name ?? nameof(MessageTask);

            return t;
        }

        public override void DoAction() {
            if (requireActiveConnection && session?.client?.Active != true) return;

            try
            {
                using var scope = MessageTask.BeginRequest?.Invoke();
                using var timing = MessageTask.BeginDatabaseTiming?.Invoke(method.Name);
                object response = method.Invoke(handler, @params);
                if (response != null) {
                    MessagePusher.PushMessage(this.session, (Message)response, routeTag, requestId: requestId);
                    if (SessionMgr.Instance.ConsumeCloseAfterNextResponse(this.session))
                    {
                        IChannel channel = this.session?.client;
                        channel?.EventLoop.Execute(() => { channel.CloseAsync(); });
                    }
                }
            }
            catch (Exception e)
            {
                logger.Error(e,
                    $"message task execute failed: handler={method?.DeclaringType?.FullName}.{method?.Name}, " +
                    $"accountId={session?.accountId ?? 0}, playerId={session?.playerId ?? 0}, " +
                    $"requestId={requestId}, routeTag={routeTag}{Environment.NewLine}{e}");
            }
        }
    }

    public class HttpMessageTask : AbstractDistributeTask
    {
        /** io session context */
        private IChannelHandlerContext context;
        /** message controller */
        private object handler;
        /** target method of the controller */
        private MethodInfo method;
        /**arguments passed to the method */
        private object[] @params;

        private static int autoId = 0;

        private static NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        public static HttpMessageTask Create(object handler, MethodInfo method, object[] @params, IChannelHandlerContext s)
        {
            HttpMessageTask t = new HttpMessageTask();
            t.distributeKey = HttpMessageTask.autoId++;

            t.handler = handler;
            t.method = method;
            t.@params = @params;
            t.context = s;

            return t;
        }

        public override void DoAction()
        {
            try
            {
                using var scope = MessageTask.BeginRequest?.Invoke();
                using var timing = MessageTask.BeginDatabaseTiming?.Invoke(method.Name);
                object response = method.Invoke(handler, @params);
                if (response != null)
                {
                    HttpRouteDispatcher.Instance.SendHttpRespones(this.context, response);
                }
            }
            catch (Exception e)
            {
                logger.Error(e,
                    $"HTTP message task execute failed: handler={method?.DeclaringType?.FullName}.{method?.Name}" +
                    $"{Environment.NewLine}{e}");
            }
        }
    }
}
