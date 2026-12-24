using Game.Core.GM_Config;
using Game.Core.Db;
using Game.Datas.DBEntities;
using SqlSugar;
using StackExchange.Redis;
using System;
using System.Configuration;
using System.Linq;
using System.Text.Json;

namespace Game.Core.GM_Tower
{
    public sealed partial class GM_TowerMgr
    {
        // Serialize cold loads with post-commit updates for this server. Never acquire a
        // player lock while holding rankGate. SQL remains authoritative for rewards.
        private readonly object rankGate = new();
        private string activeRankKey;
        private long retryRankAfter;
        private volatile bool rankConnecting;

        // ConnectionMultiplexer.Connect can block for the full connect timeout.
        // Never make an entire group of first-time readers wait behind rankGate.
        internal void WarmRankConnection()
        {
            if (!GM_ConfigMgr.Instance.UseRedis) return;
            rankConnecting = true;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { RedisService.Instance.GetRankDatabase(); }
                catch (Exception error)
                {
                    lock (rankGate) SuspendRank(error);
                }
                finally { rankConnecting = false; }
            });
        }

        private TowerRankResult ReadRedisRank(TowerSeasonDefinition season, long playerId, int limit)
        {
            if (!GM_ConfigMgr.Instance.UseRedis || rankConnecting) return null;
            lock (rankGate)
            {
                if (Environment.TickCount64 < retryRankAfter) return null;
                try
                {
                    string key = $"tower:rank:v1:{ConfigurationManager.AppSettings["ServerId"]}:{season.SeasonId}";
                    IDatabase redis = RedisService.Instance.GetRankDatabase();
                    if (!redis.IsConnected(key)) throw new InvalidOperationException("Rank Redis is disconnected.");
                    TowerRankResult hit = activeRankKey == key ? ReadBoard(redis, key, season, playerId, limit) : null;
                    if (hit != null) return hit;

                    using var dbLease = DBService.Instance.RentGame();
                    var db = dbLease.Client;
                    var rows = db.Ado.SqlQuery<TowerRankRow>(
                        "SELECT t.player_id,p.name,p.avatarId avatar_id,t.highest_floor,t.highest_floor_reached_at " +
                        "FROM player_tower_progress t JOIN player p ON p.id=t.player_id " +
                        "WHERE t.season_id=@seasonId AND t.highest_floor>0", new { seasonId = season.SeasonId });
                    ReplaceBoard(redis, key, rows.ToArray());
                    activeRankKey = key;
                    return ReadBoard(redis, key, season, playerId, limit);
                }
                catch (Exception error)
                {
                    SuspendRank(error);
                    return null;
                }
            }
        }

        private void SuspendRank(Exception error)
        {
            activeRankKey = null;
            retryRankAfter = Environment.TickCount64 + 15000;
            logger.Warn(error, "Tower Redis rank unavailable. Using MySQL until the next rebuild.");
        }

        private void PublishRank(long playerId, TowerProgressSnapshot progress) =>
            UpdateBoard(playerId, progress, null);

        internal void RefreshRankProfile(Player player) => UpdateBoard(player.id, null, player);

        private void UpdateBoard(long playerId, TowerProgressSnapshot progress, Player player)
        {
            if (!GM_ConfigMgr.Instance.UseRedis) return;
            lock (rankGate)
            {
                if (activeRankKey == null) return;
                try
                {
                    if (progress != null && !activeRankKey.EndsWith($":{progress.SeasonId}", StringComparison.Ordinal)) return;
                    IDatabase redis = RedisService.Instance.GetRankDatabase();
                    TowerRankRow row;
                    if (progress == null)
                    {
                        RedisValue existing = redis.HashGet(activeRankKey + ":members", playerId);
                        if (existing.IsNull) return;
                        row = DecodeMember(existing);
                    }
                    else
                    {
                        player = GetPlayer(playerId);
                        row = new TowerRankRow { player_id = playerId, highest_floor = progress.HighestFloor,
                            highest_floor_reached_at = progress.HighestFloorReachedAt.Value };
                    }
                    row.name = player.name;
                    row.avatar_id = player.avatarId;
                    UpsertRank(redis, activeRankKey, row);
                }
                catch (Exception error) { SuspendRank(error); }
            }
        }

        // Negative floor scores sort ascending. Redis compares equal scores bytewise,
        // so retain MySQL microseconds and all 64 ID bits without a floating-point tie break.
        internal static string EncodeMember(TowerRankRow row)
        {
            long micros = row.highest_floor_reached_at.Ticks / 10;
            ulong orderedId = unchecked((ulong)(row.player_id ^ long.MinValue));
            return FormattableString.Invariant($"{micros:D18}:{orderedId:D20}:") + JsonSerializer.Serialize(row);
        }

        private static TowerRankRow DecodeMember(string member) =>
            JsonSerializer.Deserialize<TowerRankRow>(member.AsSpan(member.IndexOf('{')));

        internal static void ReplaceBoard(IDatabase redis, string key, TowerRankRow[] rows)
        {
            string members = key + ":members";
            var entries = rows.Select(r => new SortedSetEntry(EncodeMember(r), -r.highest_floor)).ToArray();
            var index = rows.Select((r, i) => new HashEntry(r.player_id, entries[i].Element))
                .Append(new HashEntry("ready", 1)).ToArray();
            var tx = redis.CreateTransaction();
            var delete = tx.KeyDeleteAsync(new RedisKey[] { key, members });
            var add = entries.Length > 0 ? tx.SortedSetAddAsync(key, entries) : null;
            var write = tx.HashSetAsync(members, index);
            TimeSpan lifetime = TimeSpan.FromMinutes(30);
            var expireBoard = tx.KeyExpireAsync(key, lifetime);
            var expireIndex = tx.KeyExpireAsync(members, lifetime);
            if (!tx.Execute()) throw new InvalidOperationException("Rank rebuild aborted.");
            // EXEC can succeed even when a command inside the transaction failed.
            delete.GetAwaiter().GetResult();
            add?.GetAwaiter().GetResult();
            write.GetAwaiter().GetResult();
            expireBoard.GetAwaiter().GetResult();
            expireIndex.GetAwaiter().GetResult();
        }

        internal static void UpsertRank(IDatabase redis, string key, TowerRankRow row)
        {
            const string script = """
                local ttl = redis.call('pttl', KEYS[2])
                if ttl <= 0 or redis.call('hlen',KEYS[2]) ~= redis.call('zcard',KEYS[1])+1 then return 0 end
                local old = redis.call('hget',KEYS[2],ARGV[1])
                if old then redis.call('zrem',KEYS[1],old) end
                redis.call('zadd',KEYS[1],ARGV[2],ARGV[3])
                redis.call('pexpire',KEYS[1],ttl)
                redis.call('hset',KEYS[2],ARGV[1],ARGV[3])
                return 1
                """;
            redis.ScriptEvaluate(script, new RedisKey[] { key, key + ":members" },
                new RedisValue[] { row.player_id, -row.highest_floor, EncodeMember(row) });
        }

        internal static TowerRankResult ReadBoard(IDatabase redis, string key, TowerSeasonDefinition season,
            long playerId, int limit)
        {
            const string script = """
                local n = redis.call('zcard',KEYS[1])
                if redis.call('hlen',KEYS[2]) ~= n+1 or redis.call('hexists',KEYS[2],'ready') == 0 then return {} end
                local me = redis.call('hget',KEYS[2],ARGV[1])
                local rank = me and redis.call('zrank',KEYS[1],me)
                if me and not rank then return {} end
                return {n, rank or -1, me or '', redis.call('zrange',KEYS[1],0,ARGV[2])}
                """;
            var result = (RedisResult[])redis.ScriptEvaluate(script, new RedisKey[] { key, key + ":members" },
                new RedisValue[] { playerId, limit - 1 });
            if (result.Length == 0) return null;
            long rank = (long)result[1];
            return new TowerRankResult
            {
                Status = (int)Respones.OK, Season = season, TotalCount = (long)result[0],
                Self = rank < 0 ? null : MapRank(DecodeMember((string)result[2]), rank + 1),
                Top = ((RedisResult[])result[3]).Select((value, i) => MapRank(DecodeMember((string)value), i + 1)).ToArray()
            };
        }
    }
}
