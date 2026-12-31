using Framework.Core.Net;
using Game.Core.EntityMgr;
using Game.Core.GM_Tower;
using Game.Datas.Messages;
using System;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class RankModule
    {
        public static RankModule Instance { get; } = new();
        private const int PageSize = 10;

        private RankModule() { }

        public ResPullingRank HandlerPullingRank(IdSession session, ReqPullingRank request, long playerId)
        {
            if (session == null || session.accountId <= 0 || playerId <= 0 || session.playerId != playerId)
                return Error(Respones.AccountIsNotLogin, "Player is not logged in.");
            if (request == null || request.typeId != (int)RankType.TowerSeason)
                return Error(Respones.InvalidParams, "Unsupported rank type.");

            try
            {
                TowerRankResult result = GM_TowerMgr.Instance.GetCurrentRank(playerId, PageSize);
                if (result.Status != (int)Respones.OK)
                    return Error((Respones)result.Status, TowerModule.ErrorMessage(result.Status));
                return BuildResponse(result);
            }
            catch (Exception)
            {
                return Error(Respones.SystemErr, "Failed to query tower rank.");
            }
        }

        internal static ResPullingRank BuildResponse(TowerRankResult result)
        {
            // Player progression can change independently of the cached tower standings.
            var ids = result.Top.Select(entry => entry.PlayerId);
            if (result.Self != null) ids = ids.Append(result.Self.PlayerId);
            var progress = GM_AccountEntityMgr.Instance.GetPlayersByIds(ids,
                static player => (player.mainStage, player.resonanceLevel, player.baseLevel));

            long seasonEndAtUnix = TowerModule.ToUnix(result.Season.EndUtc);
            long serverNowAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return new ResPullingRank
            {
                status = (int)Respones.OK,
                selfIndex = result.Self?.Rank > int.MaxValue ? -1 : (int)(result.Self?.Rank ?? -1),
                selfRank = result.Self?.Rank ?? -1,
                totalCount = result.TotalCount,
                ranks = result.Top.Select(Map).ToArray(),
                self = result.Self == null ? null : Map(result.Self),
                seasonId = result.Season.SeasonId,
                seasonName = result.Season.Name,
                seasonEndAtUnix = seasonEndAtUnix,
                seasonRemainingSeconds = Math.Max(0, seasonEndAtUnix - serverNowAtUnix)
            };

            RankItem Map(TowerRankEntry entry)
            {
                progress.TryGetValue(entry.PlayerId, out var player);
                return new RankItem
                {
                    playerId = entry.PlayerId,
                    unick = entry.Name,
                    uface = entry.AvatarId,
                    highestFloor = entry.HighestFloor,
                    reachedAtUnix = TowerModule.ToUnix(entry.ReachedAtUtc),
                    rankNo = entry.Rank > int.MaxValue ? int.MaxValue : (int)entry.Rank,
                    mainStage = player.mainStage,
                    resonanceLevel = player.resonanceLevel,
                    baseLevel = player.baseLevel
                };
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
