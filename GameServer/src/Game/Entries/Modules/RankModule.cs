using Framework.Core.Net;
using Game.Core.GM_Rank;
using Game.Datas.Messages;
using System;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class RankModule
    {
        public static RankModule Instance { get; } = new();
        private const int PageSize = 100;

        private RankModule() { }

        public ResPullingRank HandlerPullingRank(IdSession session, ReqPullingRank request, long playerId)
        {
            if (session == null || session.accountId <= 0 || playerId <= 0 || session.playerId != playerId)
                return Error(Respones.AccountIsNotLogin, "Player is not logged in.");
            if (request == null || request.typeId != (int)RankType.RegistrationTime)
                return Error(Respones.InvalidParams, "Unsupported rank type.");

            try
            {
                RegistrationRankResult result = GM_RankMgr.Instance.GetRegistrationRank(playerId, PageSize);
                return new ResPullingRank
                {
                    status = (int)Respones.OK,
                    selfIndex = result.SelfRank > int.MaxValue ? -1 : (int)result.SelfRank,
                    selfRank = result.SelfRank,
                    totalCount = result.TotalCount,
                    ranks = result.Entries.Select(entry => new RankItem
                    {
                        playerId = entry.PlayerId,
                        unick = entry.Name,
                        uface = entry.AvatarId,
                        createTime = entry.CreateTime,
                        rankNo = entry.RankNo,
                        value = entry.CreateTime > int.MaxValue ? int.MaxValue : (int)entry.CreateTime
                    }).ToArray()
                };
            }
            catch (Exception)
            {
                return Error(Respones.SystemErr, "Failed to query registration rank.");
            }
        }

        private static ResPullingRank Error(Respones status, string message) => new()
        {
            status = (int)status,
            selfIndex = -1,
            selfRank = -1,
            errorMessage = message
        };
    }
}
