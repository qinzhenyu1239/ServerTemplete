using Game.Core.GM_Config;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Resonance;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using SqlSugar;

namespace Game.Core.GM_SkillUpgrade;

public sealed class GM_SkillUpgradeMgr
{
    public static GM_SkillUpgradeMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private SkillUpgradeConfiguration configuration => GM_ConfigMgr.Instance.Current.SkillUpgrades;

    internal void Configure(SkillUpgradeConfiguration value)
    {
        var snapshot = GM_ConfigMgr.Instance.Writable;
        snapshot.SkillUpgrades = value;
        snapshot.RegisterGroups(value.RowsById);
    }

    public SkillQueryResult GetSkills(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
            return GetSkillsLocked(playerId);
    }

    private SkillQueryResult GetSkillsLocked(long playerId)
    {
        try
        {
            var levels = GetLevels(playerId);
            return new SkillQueryResult(SkillUpgradeStatus.Success, configuration.SkillIds
                .Select(id => configuration.Describe(id, levels.GetValueOrDefault(id, 1))).ToArray());
        }
        catch (Exception exception)
        {
            Log.Error(exception, $"Failed to query skills for {playerId}");
            return new SkillQueryResult(SkillUpgradeStatus.Failed);
        }
    }

    private Dictionary<int, int> GetLevels(long playerId)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity == null) return LoadLevels(playerId);
        return (entity.uSkillUpgrade ??= new SkillUpgradeComponent(LoadLevels(playerId))).Levels;
    }

    private static Dictionary<int, int> LoadLevels(long playerId)
    {
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        return LoadLevels(db, playerId);
    }

    internal IEnumerable<int> TaskLevels(long playerId, SqlSugarClient transaction)
    {
        var levels = transaction == null ? GetLevels(playerId) : LoadLevels(transaction, playerId);
        return configuration == null ? levels.Values : configuration.SkillIds.Select(id => levels.GetValueOrDefault(id, 1));
    }

    private static Dictionary<int, int> LoadLevels(SqlSugarClient db, long playerId)
    {
        return db.Queryable<Player_skill>().Where(row => row.player_id == playerId)
            .ToList().ToDictionary(row => row.skill_id, row => (int)row.level);
    }

    public SkillUpgradeResult Upgrade(SkillUpgradeCommand command)
    {
        using var lease = PlayerOperationLock.Acquire(command.PlayerId);
        using (lease.Enter())
            return UpgradeLocked(command);
    }

    private SkillUpgradeResult UpgradeLocked(SkillUpgradeCommand command)
    {
        var playerId = command.PlayerId;
        var skillId = command.SkillId;
        var operationId = command.OperationId;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"{skillId}:{command.ExpectedLevel}"))));
        for (int attempt = 0; ; attempt++)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            try
            {
                db.Ado.BeginTran();
                var player = db.Ado.SqlQuery<Player>("SELECT id,baseLevel,resonanceLevel,resonance_exp FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Single();
                // Establish the snapshot only after serializing this player's writes.
                // Missing operation and skill keys must not acquire gap locks before INSERT.
                var previous = db.Ado.SqlQuery<Player_skill_upgrade_operation>(
                    "SELECT * FROM player_skill_upgrade_operation WHERE player_id=@playerId AND operation_id=@operationId",
                    new { playerId, operationId }).SingleOrDefault();
                if (previous != null)
                {
                    var replay = previous.request_hash == hash
                        ? JsonSerializer.Deserialize<SkillUpgradeResult>(previous.response_json)
                        : new SkillUpgradeResult(SkillUpgradeStatus.OperationConflict);
                    db.Ado.CommitTran();
                    return replay;
                }

                if (!configuration.Contains(skillId))
                {
                    db.Ado.RollbackTran();
                    return new SkillUpgradeResult(SkillUpgradeStatus.Invalid);
                }

                var row = db.Ado.SqlQuery<Player_skill>(
                    "SELECT * FROM player_skill WHERE player_id=@playerId AND skill_id=@skillId",
                    new { playerId, skillId }).SingleOrDefault();
                int level = row?.level ?? 1;
                var state = configuration.Describe(skillId, level);
                GM_TaskMgr.PendingProgress spending = default;
                SkillUpgradeResult result = ExecuteUpgrade(db, command, player.baseLevel, state, row != null, ref spending);
                if (result.Status == SkillUpgradeStatus.Success)
                    GM_ResonanceMgr.GrantExperienceLocked(db, player, configuration.ResonanceExperience(skillId, result.Skill.Level));
                var now = DateTime.UtcNow;
                bool taskChanged = result.Status == SkillUpgradeStatus.Success &&
                    GM_TaskMgr.Instance.ApplyTaskProgressLocked(db, playerId, now,
                        new TaskProgressEvent(2, 1),
                        new TaskProgressEvent(3, 1, Variant: result.Skill.Level, SubjectId: skillId)).Count > 0;
                int inserted = db.Insertable(new Player_skill_upgrade_operation
                {
                    player_id = playerId, operation_id = operationId, skill_id = skillId,
                    expected_level = checked((ushort)command.ExpectedLevel),
                    previous_level = checked((ushort)level), current_level = checked((ushort)result.Skill.Level),
                    request_hash = hash, result_status = (int)result.Status,
                    cost_snapshot_json = result.Status == SkillUpgradeStatus.Success ? JsonSerializer.Serialize(state.Costs) : null,
                    item_changes_json = result.Status == SkillUpgradeStatus.Success
                        ? ItemChangeSnapshot.Costs(state.Costs.Select(x => (x.ItemId, x.Quantity)),
                            result.Items.Select(x => (x.ItemId, x.Quantity))) : null,
                    response_json = JsonSerializer.Serialize(result), created_at = now, completed_at = now,
                    expires_at = now.AddDays(EconomicOperationPersistence.StandardRetentionDays)
                }).ExecuteCommand();
                if (inserted != 1) throw new InvalidOperationException("Skill upgrade operation could not be recorded.");
                db.Ado.CommitTran();
                spending.Publish(notifyClient: true);

                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity?.uSkillUpgrade != null)
                    entity.uSkillUpgrade.Levels[skillId] = result.Skill.Level;
                if (result.Status == SkillUpgradeStatus.Success)
                {
                    GM_ResonanceMgr.SyncCommitted(player);
                    GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.Items.ToDictionary(item => item.ItemId, item => item.Quantity));
                }
                if (taskChanged)
                    GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
                return result;
            }
            catch (Exception exception)
            {
                if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                db.Ado.RollbackTran();
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity != null) entity.uSkillUpgrade = null;
                Log.Error(exception, $"Failed to upgrade skill {skillId} for {playerId}");
                return new SkillUpgradeResult(SkillUpgradeStatus.Failed);
            }
        }
    }

    private SkillUpgradeResult ExecuteUpgrade(SqlSugarClient db, SkillUpgradeCommand command, int baseLevel,
        SkillState state, bool exists, ref GM_TaskMgr.PendingProgress spending)
    {
        if (command.ExpectedLevel != state.Level) return new(SkillUpgradeStatus.LevelChanged, state);
        if (state.Level == state.MaxLevel) return new(SkillUpgradeStatus.MaxLevel, state);
        if (baseLevel < state.RequiredBaseLevel) return new(SkillUpgradeStatus.LevelRequired, state);

        var items = GM_ItemMgr.Instance;
        var quantities = items.LockRewardQuantities(db, command.PlayerId, state.Costs.Select(cost => cost.ItemId));
        int missingItemId = state.FirstMissingItemId(quantities);
        if (missingItemId != 0)
            return new(SkillUpgradeStatus.InsufficientItems, state, MissingItemId: missingItemId);

        var remaining = new List<SkillCost>();
        foreach (var cost in state.Costs)
        {
            long quantity = items.DeductItemLocked(db, command.PlayerId, cost.ItemId, cost.Quantity, ref spending);
            if (quantity < 0) throw new InvalidOperationException("Skill upgrade item balance changed during deduction.");
            remaining.Add(new SkillCost(cost.ItemId, quantity));
        }

        int nextLevel = state.Level + 1;
        var parameters = new { playerId = command.PlayerId, skillId = state.SkillId, level = state.Level, nextLevel };
        int updated = exists
            ? db.Ado.ExecuteCommand("UPDATE player_skill SET level=@nextLevel, version=version+1 WHERE player_id=@playerId AND skill_id=@skillId AND level=@level", parameters)
            : db.Ado.ExecuteCommand("INSERT INTO player_skill(player_id, skill_id, level, version) VALUES(@playerId,@skillId,@nextLevel,1)", parameters);
        if (updated != 1) throw new InvalidOperationException("Skill level changed during upgrade.");
        return new(SkillUpgradeStatus.Success, configuration.Describe(state.SkillId, nextLevel), remaining.ToArray());
    }

    internal Dictionary<int, (int Level, DateTime? Updated)> ReadForAdmin(long id)
    {
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        var rows = db.Queryable<Player_skill>().Where(x => x.player_id == id).ToList()
            .ToDictionary(x => x.skill_id, x => (Level: (int)x.level, Updated: (DateTime?)x.updated_at));
        var levels = GM_EntityMgr.Instance.Get(id)?.uSkillUpgrade?.Levels;
        if (levels != null)
            foreach (var pair in levels)
                rows[pair.Key] = (pair.Value, rows.GetValueOrDefault(pair.Key).Updated);
        return rows;
    }
}
