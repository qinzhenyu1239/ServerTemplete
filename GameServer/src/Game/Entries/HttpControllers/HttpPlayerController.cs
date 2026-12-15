using DotNetty.Codecs.Http;
using DotNetty.Transport.Channels;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Game.Entries.HttpControllers
{
    [HttpController]
    class HttpPlayerController
    {
        private string httpAuthServerUrl = "http://127.0.0.1:6090/GetAccountId";

        private Dictionary<long, long> playerIdToOpenId = new Dictionary<long, long>();
        private Dictionary<long, long> openIdToPlayerId = new Dictionary<long, long>();

        [HttpRequestMapping("/GetPlayerId")]
        public object DoGetPlayerIdAction(IFullHttpRequest request)
        {
            if (request.Content.ReadableBytes <= 0)
            {
                return null;
            }

            byte[] data = new byte[request.Content.ReadableBytes];
            request.Content.ReadBytes(data);

            long openId = UtilsHelper.ReadLongLE(data, 0);
            long playerId = 0;
            if (this.openIdToPlayerId.ContainsKey(openId))
            {
                playerId = this.openIdToPlayerId[openId];
            }

            byte[] body = new byte[8];
            UtilsHelper.WriteULongLE(body, 0, (ulong)playerId);
            return body;
        }


        [HttpRequestMapping("/ReqSelectPlayer")]
        public async void DoReqSelectPlayerAction(IChannelHandlerContext ctx, IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqSelectPlayer>(request, out long openId);
            if (msg == null) return;
            ResSelectPlayer res;
            long accountId = await HttpUtils.HttpPost(httpAuthServerUrl, openId);
            if (accountId <= 0) {
                res = new ResSelectPlayer();
                res.status = (int)Respones.InvalidOpt;
                HttpRouteDispatcher.Instance.SendHttpRespones(ctx, res);
                return;
            }

            res = PlayerModule.Instance.HandlerHttpReqSelectPlayer(msg, accountId);
            if (res.status == (int)Respones.OK) {
                if (!this.openIdToPlayerId.ContainsKey(openId)) {
                    this.openIdToPlayerId[openId] = res.playerId;
                }

                if (!this.playerIdToOpenId.ContainsKey(res.playerId)) {
                    this.playerIdToOpenId[res.playerId] = openId;
                }
            }
            HttpRouteDispatcher.Instance.SendHttpRespones(ctx, res);
        }

        [HttpRequestMapping("/ReqPullingPlayerData")]
        public async void DoReqPullingPlayerDataAction(IChannelHandlerContext ctx, IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqPullingPlayerData>(request, out long openId);
            if (msg == null) return;
            ResPullingPlayerData res;
            long accountId = await HttpUtils.HttpPost(httpAuthServerUrl, openId);
            if (accountId <= 0)
            {
                res = new ResPullingPlayerData();
                res.status = (int)Respones.InvalidOpt;
                HttpRouteDispatcher.Instance.SendHttpRespones(ctx, res);
                return;
            }
            res = PlayerModule.Instance.HandlerHttpReqPullingPlayerData(msg, accountId);
            if (res.status == (int)Respones.OK)
            {
                if (!this.openIdToPlayerId.ContainsKey(openId))
                {
                    this.openIdToPlayerId[openId] = res.playerId;
                }

                if (!this.playerIdToOpenId.ContainsKey(res.playerId))
                {
                    this.playerIdToOpenId[res.playerId] = openId;
                }
            }
            HttpRouteDispatcher.Instance.SendHttpRespones(ctx, res);
        }

        [HttpRequestMapping("/ReqRecvLoginBonues")]
        public object DoReqRecvLoginBonues(IFullHttpRequest request) {
            var msg = HttpMessageReader.Read<ReqRecvLoginBonues>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerRecvLoginBonues(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqPullingBonuesList")]
        public object DoReqPullingBonuesList(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqPullingBonuesList>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqPullingBonuesList(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqRecvBonues")]
        public object DoReqRecvBonues(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqRecvBonues>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqRecvBonues(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqTestUpdateGooods")]
        public object DoReqTestUpdateGoods(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqTestUpdateGooods>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqTestUpdatesGoods(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqPullingMailMsg")]
        public object DoReqPullingMailMsg(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqPullingMailMsg>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqPullingMailMsg(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqUpdateMailMsg")]
        public object DoReqUpdateMailMsg(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqUpdateMailMsg>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqUpdateMailMsg(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqPullingRank")]
        public object DoReqPullingRank(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqPullingRank>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return RankModule.Instance.HandlerPullingRank(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqPullingPackData")]
        public object DoReqPullingPackData(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqPullingPackData>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqPullingPackData(null, msg, playerId);
        }

        [HttpRequestMapping("/ReqExchangeProduct")]
        public object DoReqExchangeProduct(IFullHttpRequest request)
        {
            var msg = HttpMessageReader.Read<ReqExchangeProduct>(request, out long openId);
            if (msg == null || !openIdToPlayerId.TryGetValue(openId, out long playerId)) return null;
            return PlayerModule.Instance.HandlerReqExchangeProduct(null, msg, playerId);
        }
    }
}
