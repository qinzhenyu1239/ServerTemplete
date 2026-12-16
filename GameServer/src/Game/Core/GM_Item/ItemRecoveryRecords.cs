using System;
using System.Collections.Generic;
using System.Text.Json;
using SqlSugar;

namespace Game.Core.GM_Item
{
    internal enum RecoveryType : byte
    {
        Natural = 1, DailyRefill = 2, DailyReset = 3, WeeklyReset = 4, MonthlyReset = 5
    }

    // Scoped to one player's settlement. Always flush before the balance transaction commits.
    internal sealed class ItemRecoveryBatch
    {
        private Dictionary<RecoveryType, List<ItemChangeSnapshot>> changes;

        public void Add(RecoveryType type, int itemId, long before, long after)
        {
            if (before == after) return;
            changes ??= new();
            if (!changes.TryGetValue(type, out var items))
                changes[type] = items = new();
            items.Add(new ItemChangeSnapshot(itemId, before, after));
        }

        public void Save(SqlSugarClient db, long playerId)
        {
            if (changes == null) return;
            foreach (var pair in changes)
            {
                if (db.Ado.ExecuteCommand(
                    "INSERT INTO player_item_recovery_record (player_id,recovery_type,item_changes_json,created_at) " +
                    "VALUES (@playerId,@type,@json,UTC_TIMESTAMP(6))",
                    new { playerId, type = (byte)pair.Key, json = JsonSerializer.Serialize(pair.Value) }) != 1)
                    throw new InvalidOperationException("Failed to record item recovery.");
            }
            changes = null;
        }
    }
}
