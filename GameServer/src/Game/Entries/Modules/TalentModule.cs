using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Talent;
using Game.Core.GM_Tower;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class TalentModule
    {
        public static readonly TalentModule Instance = new();
        private readonly TokenBucketRateLimiter<long> saveLimiter =
            new(12, 3, TimeSpan.FromMinutes(10));
        private readonly TokenBucketRateLimiter<string> ipLimiter =
            new(100, 20, TimeSpan.FromMinutes(10), StringComparer.Ordinal);
        private TalentModule() { }

        public void Init()
        {
            TowerConfiguration towerConfig = GM_TowerMgr.Instance.Configuration;
            TalentConfiguration configuration = TalentConfiguration.Build(
                ExcelUtils.GetConfigDatas<Game.Datas.Excels.TalentTree>(nameof(Game.Datas.Excels.TalentTree)),
                towerConfig.Seasons);
            GM_TalentMgr.Instance.Configure(configuration,
                utcNow => towerConfig.GetCurrentSeason(utcNow)?.SeasonId);
        }

        public ResGetTalentState HandleGet(IdSession session, ReqGetTalentState request, long playerId)
        {
            if (!IsLoggedIn(playerId)) return GetError(Respones.AccountIsNotLogin);
            if (request == null) return GetError(Respones.InvalidParams);
            TalentQueryResult result = GM_TalentMgr.Instance.GetState(playerId);
            return new ResGetTalentState
            {
                status = (int)MapStatus(result.Status),
                errorMessage = ErrorText(result.Status),
                snapshot = MapSnapshot(result.Snapshot)
            };
        }

        public ResSaveTalentState HandleSave(
            IdSession session,
            ReqSaveTalentState request,
            long playerId)
        {
            if (!CanMutate(session, playerId))
                return SaveError(Respones.AccountIsNotLogin, request?.operationId);
            if (request == null || request.seasonId <= 0 || request.expectedRevision < 0 ||
                request.nodes == null || request.nodes.Any(node => node == null) ||
                !OperationIdValidator.IsValid(request.operationId))
                return SaveError(Respones.InvalidParams, request?.operationId);
            string ip = RequestRateLimiter.GetIp(session.client);
            if ((!string.IsNullOrWhiteSpace(ip) && !ipLimiter.TryAcquire(ip)) ||
                !saveLimiter.TryAcquire(playerId))
                return SaveError(Respones.RequestRateLimited, request.operationId);

            TalentSaveResult result = GM_TalentMgr.Instance.Save(new TalentSaveCommand
            {
                PlayerId = playerId,
                OperationId = request.operationId,
                SeasonId = request.seasonId,
                ExpectedRevision = request.expectedRevision,
                Nodes = request.nodes.Select(MapNode).ToArray()
            });
            return new ResSaveTalentState
            {
                status = (int)MapStatus(result.Status),
                errorMessage = ErrorText(result.Status),
                operationId = result.OperationId,
                snapshot = MapSnapshot(result.Snapshot)
            };
        }

        private static TalentNodeSnapshot MapNode(TalentNodeStateMessage node) => new()
        {
            TreeType = node.treeType,
            TreeId = node.treeId,
            TalentId = node.talentId,
            Level = node.level
        };

        private static TalentSnapshotMessage MapSnapshot(TalentSnapshot snapshot) => snapshot == null ? null : new()
        {
            seasonId = snapshot.SeasonId,
            revision = snapshot.Revision,
            talentPointItemId = snapshot.TalentPointItemId,
            talentPointBalance = snapshot.TalentPointBalance,
            nodes = snapshot.Nodes.Select(node => new TalentNodeStateMessage
            {
                treeType = node.TreeType,
                treeId = node.TreeId,
                talentId = node.TalentId,
                level = node.Level
            }).ToList()
        };

        private static Respones MapStatus(TalentStatus status) => status switch
        {
            TalentStatus.Success => Respones.OK,
            TalentStatus.Invalid => Respones.InvalidParams,
            TalentStatus.SeasonClosed => Respones.TalentSeasonClosed,
            TalentStatus.ConfigError => Respones.TalentConfigError,
            TalentStatus.PointNotEnough => Respones.TalentPointNotEnough,
            TalentStatus.RuleMismatch => Respones.TalentRuleMismatch,
            TalentStatus.VersionConflict => Respones.TalentVersionConflict,
            TalentStatus.Conflict => Respones.EconomicOperationConflict,
            _ => Respones.TalentSaveFailed
        };

        private static string ErrorText(TalentStatus status) => status switch
        {
            TalentStatus.Success => null,
            TalentStatus.Invalid => "天赋请求参数无效。",
            TalentStatus.SeasonClosed => "当前没有开放的天赋赛季。",
            TalentStatus.ConfigError => "天赋或天赋点道具配置错误。",
            TalentStatus.PointNotEnough => "天赋点不足。",
            TalentStatus.RuleMismatch => "天赋方案不符合配置规则。",
            TalentStatus.VersionConflict => "天赋已在其他请求中修改，请刷新后重试。",
            TalentStatus.Conflict => "操作标识与之前的天赋请求不一致。",
            _ => "天赋保存失败，请刷新后重试。"
        };

        private static bool IsLoggedIn(long playerId) => playerId > 0 &&
            GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null;

        private static bool CanMutate(IdSession session, long playerId) => IsLoggedIn(playerId) &&
            session != null && session.playerId == playerId &&
            ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);

        private static ResGetTalentState GetError(Respones status) => new()
            { status = (int)status, errorMessage = "天赋状态读取失败。" };

        private static ResSaveTalentState SaveError(Respones status, string operationId) => new()
            { status = (int)status, errorMessage = "天赋保存请求无效。", operationId = operationId };
    }
}
