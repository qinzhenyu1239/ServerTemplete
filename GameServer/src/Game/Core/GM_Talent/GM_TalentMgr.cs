using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Talent
{
    public sealed class GM_TalentMgr
    {
        private sealed class NodeRow
        {
            public int tree_type { get; set; }
            public int tree_id { get; set; }
            public int talent_id { get; set; }
            public ushort level { get; set; }
            public ulong revision { get; set; }
        }

        public static readonly GM_TalentMgr Instance = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private TalentConfiguration configuration
        { get => GM_ConfigMgr.Instance.Current.Talents; set => GM_ConfigMgr.Instance.Writable.Talents = value; }
        private Func<DateTime, int?> currentSeason
        { get => GM_ConfigMgr.Instance.Current.CurrentSeason; set => GM_ConfigMgr.Instance.Writable.CurrentSeason = value; }
        private GM_TalentMgr() { }

        public void Configure(TalentConfiguration value, Func<DateTime, int?> seasonProvider)
        {
            configuration = value ?? throw new ArgumentNullException(nameof(value));
            currentSeason = seasonProvider ?? throw new ArgumentNullException(nameof(seasonProvider));
        }

        public TalentQueryResult GetState(long playerId)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(playerId);
            using (playerLock.Enter())
            {
                try
                {
                    int? seasonId = currentSeason?.Invoke(DateTime.UtcNow);
                    if (!seasonId.HasValue)
                        return QueryFailure(TalentStatus.SeasonClosed);
                    if (!Configured(seasonId.Value))
                        return QueryFailure(TalentStatus.ConfigError);
                    using var dbLease = DBService.Instance.RentGame();
                    var db = dbLease.Client;
                    return new TalentQueryResult
                    {
                        Status = TalentStatus.Success,
                        Snapshot = ReadSnapshot(db, playerId, seasonId.Value)
                    };
                }
                catch (Exception exception)
                {
                    logger.Error(exception, $"Failed to query talents for player {playerId}.");
                    return QueryFailure(TalentStatus.Failed);
                }
            }
        }

        public TalentSaveResult Save(TalentSaveCommand command)
        {
            if (command == null || command.PlayerId <= 0 || command.ExpectedRevision < 0 ||
                command.SeasonId <= 0 || command.Nodes == null ||
                !OperationIdValidator.IsValid(command.OperationId))
                return Failure(TalentStatus.Invalid, command?.OperationId);
            if (command.Nodes.Any(node => node == null))
                return Failure(TalentStatus.RuleMismatch, command.OperationId);
            TalentNodeSnapshot[] requested = command.Nodes.OrderBy(node => node.TreeType)
                .ThenBy(node => node.TreeId).ThenBy(node => node.TalentId).ToArray();
            if (requested.Any(node => node == null) ||
                requested.Select(node => node.TalentId).Distinct().Count() != requested.Length)
                return Failure(TalentStatus.Invalid, command.OperationId);

            string canonical = string.Join(",", requested.Select(node =>
                $"{node.TreeType}:{node.TreeId}:{node.TalentId}:{node.Level}"));
            string requestHash = OperationRequestHasher.Compute(
                command.SeasonId, command.ExpectedRevision, canonical);
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(command.PlayerId);
            using (playerLock.Enter())
                return SaveLocked(command, requested, requestHash);
        }

        private TalentSaveResult SaveLocked(
            TalentSaveCommand command,
            TalentNodeSnapshot[] requested,
            string requestHash)
        {
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    LockPlayer(db, command.PlayerId);
                    TalentSaveResult previous = TalentOperationRepository.Instance.TryBegin(db, command, requestHash);
                    if (previous != null)
                    {
                        db.Ado.CommitTran();
                        InvalidateItems(command.PlayerId);
                        return previous;
                    }

                    int? activeSeason = currentSeason?.Invoke(DateTime.UtcNow);
                    if (!activeSeason.HasValue || activeSeason.Value != command.SeasonId)
                        return CompleteFailure(db, command, TalentStatus.SeasonClosed);
                    IReadOnlyDictionary<int, TalentNodeDefinition> definitions =
                        configuration?.GetSeason(command.SeasonId);
                    int pointItemId = configuration?.GetPointItemId(command.SeasonId) ?? 0;
                    long pointItemMaximum = configuration?.GetPointItemMaximum(command.SeasonId) ?? 0L;
                    if (definitions == null || pointItemId <= 0)
                        return CompleteFailure(db, command, TalentStatus.ConfigError);

                    // LockPlayer serializes saves before the first snapshot read. A range
                    // lock on a missing season can block another player's first insert.
                    List<NodeRow> existing = ReadRows(db, command.PlayerId, command.SeasonId);
                    long currentRevision = GetRevision(existing);
                    if (currentRevision != command.ExpectedRevision)
                        return CompleteFailure(db, command, TalentStatus.VersionConflict,
                            ReadSnapshot(db, command.PlayerId, command.SeasonId));
                    if (!ValidateRequested(requested, definitions) ||
                        existing.Any(row => !requested.Any(node => node.TreeType == row.tree_type)))
                        return CompleteFailure(db, command, TalentStatus.RuleMismatch);

                    long oldCost = Cost(existing.Select(row => new TalentNodeSnapshot
                        { TalentId = row.talent_id, Level = row.level }), definitions);
                    long newCost = Cost(requested, definitions);
                    long balance = GM_ItemMgr.Instance.LockRewardQuantities(
                        db, command.PlayerId, new[] { pointItemId })[pointItemId];
                    long difference = checked(newCost - oldCost);
                    long previousBalance = balance;
                    GM_TaskMgr.PendingProgress spending = default;
                    if (difference > 0)
                    {
                        long remaining = GM_ItemMgr.Instance.DeductItemLocked(
                            db, command.PlayerId, pointItemId, difference, ref spending);
                        if (remaining < 0)
                        {
                            var failure = CompleteFailure(db, command, TalentStatus.PointNotEnough);
                            spending.Publish(notifyClient: true);
                            return failure;
                        }
                        balance = remaining;
                    }
                    else if (difference < 0)
                    {
                        long refund = checked(-difference);
                        if (pointItemMaximum > 0 && balance > pointItemMaximum - refund)
                            return CompleteFailure(db, command, TalentStatus.ConfigError);
                        if (db.Ado.ExecuteCommand(
                            "UPDATE player_item SET quantity=quantity+@refund WHERE player_id=@playerId " +
                            "AND item_id=@itemId AND affix_id IS NULL",
                            new { refund, playerId = command.PlayerId, itemId = pointItemId }) != 1)
                            throw new InvalidOperationException("Failed to refund talent points.");
                        balance = checked(balance + refund);
                    }

                    long nextRevision = checked(currentRevision + 1);
                    if (existing.Count != 0)
                    {
                        int removed = db.Ado.ExecuteCommand(
                            "DELETE FROM player_talent_node WHERE player_id=@playerId AND season_id=@seasonId AND revision=@currentRevision",
                            new { playerId = command.PlayerId, seasonId = command.SeasonId, currentRevision });
                        if (removed != existing.Count)
                            throw new InvalidOperationException("Talent revision changed during save.");
                    }
                    InsertNodes(db, command.PlayerId, command.SeasonId, nextRevision, requested);

                    var result = new TalentSaveResult
                    {
                        Status = TalentStatus.Success,
                        OperationId = command.OperationId,
                        Snapshot = Snapshot(command.SeasonId, nextRevision, balance, pointItemId, requested)
                    };
                    TalentOperationRepository.Instance.Complete(
                        db, command.PlayerId, command.OperationId, result,
                        difference == 0 ? null : new ItemChangeSnapshot(pointItemId, previousBalance, balance));
                    db.Ado.CommitTran();
                    spending.Publish(notifyClient: true);
                    GM_ItemMgr.Instance.SyncCommittedQuantities(command.PlayerId,
                        new Dictionary<int, long> { [pointItemId] = balance });
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    TryRollback(db);
                    return Failure(TalentStatus.Conflict, command.OperationId);
                }
                catch (Exception exception)
                {
                    if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                    TryRollback(db);
                    InvalidateItems(command.PlayerId);
                    logger.Error(exception, $"Talent save failed for player {command.PlayerId}.");
                    return Failure(TalentStatus.Failed, command.OperationId);
                }
            }
        }

        private static void InsertNodes(SqlSugarClient db, long playerId, int seasonId, long revision,
            TalentNodeSnapshot[] nodes)
        {
            foreach (var batch in nodes.Chunk(256))
            {
                var parameters = new List<SugarParameter>(3 + 4 * batch.Length)
                {
                    new("@playerId", playerId), new("@seasonId", seasonId), new("@revision", revision)
                };
                var values = new string[batch.Length];
                for (int i = 0; i < batch.Length; i++)
                {
                    var node = batch[i];
                    parameters.Add(new($"@type{i}", node.TreeType));
                    parameters.Add(new($"@tree{i}", node.TreeId));
                    parameters.Add(new($"@talent{i}", node.TalentId));
                    parameters.Add(new($"@level{i}", node.Level));
                    values[i] = $"(@playerId,@seasonId,@type{i},@tree{i},@talent{i},@level{i},@revision,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))";
                }
                int inserted = db.Ado.ExecuteCommand(
                    "INSERT INTO player_talent_node " +
                    "(player_id,season_id,tree_type,tree_id,talent_id,level,revision,created_at,updated_at) VALUES " +
                    string.Join(",", values), parameters.ToArray());
                if (inserted != batch.Length) throw new InvalidOperationException("Incomplete talent node save.");
            }
        }

        private TalentSaveResult CompleteFailure(
            SqlSugarClient db,
            TalentSaveCommand command,
            TalentStatus status,
            TalentSnapshot snapshot = null)
        {
            var result = new TalentSaveResult
            {
                Status = status,
                OperationId = command.OperationId,
                Snapshot = snapshot
            };
            TalentOperationRepository.Instance.Complete(
                db, command.PlayerId, command.OperationId, result);
            db.Ado.CommitTran();
            return result;
        }

        private bool Configured(int seasonId) => configuration?.Configured(seasonId) == true;

        internal static bool ValidateRequested(
            IReadOnlyList<TalentNodeSnapshot> nodes,
            IReadOnlyDictionary<int, TalentNodeDefinition> definitions)
        {
            if (nodes == null || nodes.Count == 0 || nodes.Any(node => node == null) ||
                nodes.Select(node => node.TalentId).Distinct().Count() != nodes.Count)
                return false;
            foreach (IGrouping<int, TalentNodeSnapshot> treeType in nodes.GroupBy(node => node.TreeType))
                if (treeType.Select(node => node.TreeId).Distinct().Count() != 1)
                    return false;

            foreach (IGrouping<(int TreeType, int TreeId), TalentNodeSnapshot> tree in
                nodes.GroupBy(node => (node.TreeType, node.TreeId)))
            {
                TalentNodeDefinition[] configured = definitions.Values.Where(node =>
                    node.TreeType == tree.Key.TreeType && node.TreeId == tree.Key.TreeId).ToArray();
                TalentNodeSnapshot[] submitted = tree.ToArray();
                if (configured.Length == 0 ||
                    !configured.Select(node => node.TalentId).OrderBy(id => id).SequenceEqual(
                        submitted.Select(node => node.TalentId).OrderBy(id => id)))
                    return false;
            }

            var levels = nodes.ToDictionary(node => node.TalentId, node => node.Level);
            foreach (TalentNodeSnapshot node in nodes)
            {
                if (!definitions.TryGetValue(node.TalentId, out TalentNodeDefinition definition) ||
                    definition.TreeType != node.TreeType || definition.TreeId != node.TreeId ||
                    node.Level < 0 || node.Level > definition.MaxLevel ||
                    definition.IsMajor && node.Level > 1)
                    return false;
                if (node.Level > 0 && definition.Parents.Any(parent =>
                    !levels.TryGetValue(parent, out int parentLevel) || parentLevel <= 0))
                    return false;
                if (!definition.IsMajor && node.Level > 0)
                {
                    long lowerFloorCost = nodes.Where(other =>
                        other.TreeType == node.TreeType && other.TreeId == node.TreeId &&
                        definitions[other.TalentId].Floor < definition.Floor)
                        .Sum(other => checked((long)other.Level * definitions[other.TalentId].PointCost));
                    if (lowerFloorCost < definition.Floor) return false;
                }
            }
            return nodes.Where(node => definitions[node.TalentId].IsMajor && node.Level > 0)
                .GroupBy(node => node.TreeType).All(group => group.Count() <= 1);
        }

        private static long Cost(
            IEnumerable<TalentNodeSnapshot> nodes,
            IReadOnlyDictionary<int, TalentNodeDefinition> definitions) =>
            nodes.Sum(node => definitions.TryGetValue(node.TalentId, out TalentNodeDefinition definition)
                ? checked((long)node.Level * definition.PointCost)
                : 0L);

        private TalentSnapshot ReadSnapshot(
            SqlSugarClient db,
            long playerId,
            int seasonId)
        {
            List<NodeRow> rows = ReadRows(db, playerId, seasonId);
            int pointItemId = configuration?.GetPointItemId(seasonId) ?? 0;
            long balance = pointItemId <= 0 ? 0 :
                db.Ado.SqlQuery<long>(
                    "SELECT quantity FROM player_item WHERE player_id=@playerId AND item_id=@itemId " +
                    "AND affix_id IS NULL",
                    new { playerId, itemId = pointItemId }).SingleOrDefault();
            return Snapshot(seasonId, GetRevision(rows), balance, pointItemId,
                rows.Select(row => new TalentNodeSnapshot
                {
                    TreeType = row.tree_type,
                    TreeId = row.tree_id,
                    TalentId = row.talent_id,
                    Level = row.level
                }).ToArray());
        }

        private TalentSnapshot Snapshot(
            int seasonId,
            long revision,
            long balance,
            int talentPointItemId,
            IReadOnlyList<TalentNodeSnapshot> nodes) => new()
        {
            SeasonId = seasonId,
            Revision = revision,
            TalentPointItemId = talentPointItemId,
            TalentPointBalance = balance,
            Nodes = nodes.OrderBy(node => node.TreeType).ThenBy(node => node.TreeId)
                .ThenBy(node => node.TalentId).ToArray()
        };

        private static List<NodeRow> ReadRows(
            SqlSugarClient db,
            long playerId,
            int seasonId) => db.Ado.SqlQuery<NodeRow>(
                "SELECT tree_type,tree_id,talent_id,level,revision FROM player_talent_node " +
                "WHERE player_id=@playerId AND season_id=@seasonId ORDER BY tree_type,tree_id,talent_id",
                new { playerId, seasonId });

        private static long GetRevision(IReadOnlyCollection<NodeRow> rows)
        {
            if (rows.Count == 0) return 0;
            ulong[] revisions = rows.Select(row => row.revision).Distinct().ToArray();
            if (revisions.Length != 1 || revisions[0] > long.MaxValue)
                throw new InvalidOperationException("Talent nodes contain inconsistent revisions.");
            return (long)revisions[0];
        }

        private static void LockPlayer(SqlSugarClient db, long playerId)
        {
            if (db.Ado.SqlQuery<long>(
                "SELECT id FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Count != 1)
                throw new InvalidOperationException("Player does not exist.");
        }

        private static void InvalidateItems(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) entity.uItem = default;
        }

        private static TalentQueryResult QueryFailure(TalentStatus status) => new() { Status = status };
        private static TalentSaveResult Failure(TalentStatus status, string operationId) => new()
            { Status = status, OperationId = operationId };
        private static void TryRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); } catch { }
        }

        internal List<Game.Datas.DBEntities.Player_talent_node> ReadForAdmin(long id, int offset, int limit)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return db.Queryable<Game.Datas.DBEntities.Player_talent_node>().Where(t => t.player_id == id)
                .OrderBy("season_id DESC, tree_type, tree_id, talent_id").Skip(offset).Take(limit).ToList();
        }
    }
}
