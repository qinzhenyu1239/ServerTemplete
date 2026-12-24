using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Framework.Core.Concurrency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Tower;
using Game.Core.GM_BaseProgress;
using Game.Datas.DBEntities;

namespace Game.Core.GM_PlayerProfile
{
    public sealed class GM_PlayerProfileMgr
    {
        public static GM_PlayerProfileMgr Instance { get; } = new GM_PlayerProfileMgr();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private static readonly Meter ProfileMeter = new("Game.PlayerProfile");
        private static readonly Histogram<double> UpdateDuration =
            ProfileMeter.CreateHistogram<double>("game.player_profile.update.duration", "ms");
        private GM_PlayerProfileMgr() { }
        public PlayerBasicInfoResult GetBasicInfo(long playerId)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return GetBasicInfoLocked(playerId);
        }
        private PlayerBasicInfoResult GetBasicInfoLocked(long playerId)
        {
            try
            {
                var player = ReadPlayer(playerId);
                return player == null ? Result(PlayerProfileStatus.NotFound) : Success(player);
            }
            catch (Exception error) { logger.Error(error, "Failed to load player basic info."); return Result(PlayerProfileStatus.Failed); }
        }
        public PlayerBasicInfoResult UpdateBasicInfo(long playerId, long accountId, PlayerProfileUpdate update)
        {
            if (playerId <= 0 || accountId <= 0 || update?.IsValid() != true) return Result(PlayerProfileStatus.InvalidInput);
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                try
                {
                    var player = ReadPlayer(playerId);
                    if (player == null || player.accountId != accountId) return Result(PlayerProfileStatus.NotFound);
                    bool rename = update.Includes(ProfileField.Name);
                    string name = rename ? update.Name.Trim() : null;
                    int? avatarId = rename ? null : update.AvatarId;

                    long start = Stopwatch.GetTimestamp();
                    bool unchanged = rename ? player.name == name : player.avatarId == avatarId;
                    if (!WriteProfile(playerId, accountId, name, avatarId, unchanged)) return Result(PlayerProfileStatus.NotFound);
                    long written = Stopwatch.GetTimestamp();
                    player = GM_AccountEntityMgr.Instance.ApplyCommittedProfile(player, name, avatarId);
                    long cached = Stopwatch.GetTimestamp();
                    GM_TowerMgr.Instance.RefreshRankProfile(player);
                    long ranked = Stopwatch.GetTimestamp();
                    RecordDuration("database", start, written);
                    RecordDuration("cache", written, cached);
                    RecordDuration("rank", cached, ranked);
                    return Success(player);
                }
                catch (Exception error)
                {
                    logger.Error(error, "Failed to update player profile."); return Result(PlayerProfileStatus.Failed);
                }
            }
        }
        private static void RecordDuration(string stage, long start, long end) =>
            UpdateDuration.Record(Stopwatch.GetElapsedTime(start, end).TotalMilliseconds,
                new KeyValuePair<string, object>("stage", stage));

        private static bool WriteProfile(long id, long accountId, string name, int? avatarId, bool verifyFirst)
        {
            // A single assignment is atomic. The ownership check must be part of the write even on a cache hit.
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            const string owner = " WHERE id=@id AND accountId=@accountId";
            Player ReadCurrent() => db.Ado.SqlQuerySingle<Player>(
                "SELECT name, avatarId FROM player" + owner, new { id, accountId });
            bool Matches(Player row) => name != null ? row.name == name : row.avatarId == avatarId;

            // A cached match is only a hint. Ownership or the stored value may have changed.
            if (verifyFirst)
            {
                var stored = ReadCurrent();
                if (stored == null) return false;
                if (Matches(stored)) return true;
            }
            int affected = name != null
                ? db.Ado.ExecuteCommand("UPDATE player SET name=@name" + owner, new { id, accountId, name })
                : db.Ado.ExecuteCommand("UPDATE player SET avatarId=@avatarId" + owner, new { id, accountId, avatarId });
            if (affected == 1) return true;
            if (affected != 0) throw new InvalidOperationException("Unexpected player update count.");

            // With UseAffectedRows enabled a repeated value also returns zero. Verify it before updating the cache.
            var current = ReadCurrent();
            if (current == null) return false;
            if (!Matches(current))
                throw new InvalidOperationException("Player profile value was not persisted.");
            return true;
        }
        private static PlayerBasicInfoResult Result(PlayerProfileStatus status) => new PlayerBasicInfoResult { Status = status };
        private static PlayerBasicInfoResult Success(Player player)
        {
            // Both profile operations only report progress already loaded for this season.
            var towerManager = GM_TowerMgr.Instance;
            var tower = towerManager.GetCachedProgressForPlayerLocked(
                player, towerManager.GetCurrentSeason(DateTime.UtcNow));
            BaseProgress progress = GM_BaseProgressMgr.Instance.Describe(player);
            return new PlayerBasicInfoResult
            {
                Status = PlayerProfileStatus.Success,
                Info = new PlayerBasicInfoSnapshot
                {
                    PlayerId = player.id, Name = player.name ?? string.Empty, AvatarId = player.avatarId, CreateTime = player.createTime,
                    BaseLevel = player.baseLevel, MainStage = player.mainStage, ResonanceLevel = player.resonanceLevel,
                    BaseExp = progress.Exp, BaseExpToNextLevel = progress.ExpToNextLevel, BaseMaxLevel = progress.MaxLevel,
                    TowerHighestFloor = tower?.HighestFloor ?? 0, TowerSeasonId = tower?.SeasonId ?? 0,
                    Signature = string.Empty, DisplayAchievementIds = new int[7], DisplayCharacterIds = new long[6]
                }
            };
        }
        private static Player ReadPlayer(long playerId)
        {
            if (playerId <= 0) return null;
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uPlayer.playerInfo?.id == playerId) return entity.uPlayer.playerInfo;
            var player = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
            if (player != null && entity != null) entity.uPlayer.playerInfo = player;
            return player;
        }
    }
}
