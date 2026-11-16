using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Rank
{
    public sealed class RegistrationRankEntry
    {
        public long PlayerId { get; init; }
        public string Name { get; init; }
        public int AvatarId { get; init; }
        public long CreateTime { get; init; }
        public int RankNo { get; init; }
    }

    public sealed class RegistrationRankResult
    {
        public bool Success { get; init; }
        public long TotalCount { get; init; }
        public long SelfRank { get; init; }
        public IReadOnlyList<RegistrationRankEntry> Entries { get; init; } = Array.Empty<RegistrationRankEntry>();
    }

    public sealed class GM_RankMgr
    {
        public const string RegistrationRankKey = "rank:registration:create_time";
        public static GM_RankMgr Instance { get; } = new();
        private const int RedisDatabase = 3;
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private GM_RankMgr() { }

        public void Init() => InitializeRegistrationRank();

        public void InitializeRegistrationRank()
        {
            using var db = DBService.Instance.GetGameInstance();
            Player[] players = db.Queryable<Player>()
                .Where(player => player.createTime > 0)
                .Select(player => new Player { id = player.id, createTime = player.createTime })
                .ToArray();
            var entries = players.Select(player => new SortedSetEntry(Member(player.id), player.createTime)).ToArray();
            RedisService.Instance.SortedSetReplace(RegistrationRankKey, entries, RedisDatabase);
            logger.Info("Registration rank initialized: {0} players.", entries.Length);
        }

        public void RefreshRegistrationRank(long playerId, long createTime)
        {
            if (playerId <= 0 || createTime <= 0) return;
            RedisService.Instance.SortedSetAdd(RegistrationRankKey, Member(playerId), createTime, RedisDatabase);
        }

        public RegistrationRankResult GetRegistrationRank(long playerId, int limit = 100)
        {
            if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
            SortedSetEntry[] ranked = RedisService.Instance.SortedSetRangeByRankWithScores(
                RegistrationRankKey, limit, Order.Ascending, RedisDatabase);
            long? selfIndex = playerId > 0
                ? RedisService.Instance.SortedSetRank(RegistrationRankKey, Member(playerId), Order.Ascending, RedisDatabase)
                : null;
            long total = RedisService.Instance.SortedSetLength(RegistrationRankKey, RedisDatabase);
            long[] ids = ranked.Select(entry => ParseMember(entry.Element)).ToArray();
            Dictionary<long, Player> players =
                GM_AccountEntityMgr.Instance.GetPlayersByIds(ids);
            var result = new List<RegistrationRankEntry>(ids.Length);
            for (int i = 0; i < ids.Length; i++)
            {
                if (!players.TryGetValue(ids[i], out Player player)) continue;
                result.Add(new RegistrationRankEntry
                {
                    PlayerId = player.id,
                    Name = player.name ?? string.Empty,
                    AvatarId = player.avatarId,
                    CreateTime = player.createTime,
                    RankNo = i + 1
                });
            }
            return new RegistrationRankResult
            {
                Success = true,
                TotalCount = total,
                SelfRank = selfIndex.HasValue ? selfIndex.Value + 1 : -1,
                Entries = result
            };
        }

        private static string Member(long playerId) => playerId.ToString("D20", System.Globalization.CultureInfo.InvariantCulture);
        private static long ParseMember(string member) => long.Parse(member, System.Globalization.CultureInfo.InvariantCulture);
    }
}
