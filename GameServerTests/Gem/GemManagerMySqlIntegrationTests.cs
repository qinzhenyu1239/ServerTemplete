using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Gem;

[Collection("Gem manager")]
public sealed class GemManagerMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async System.Threading.Tasks.Task SynthesisAndSlots_PreserveInstancesRulesAndIdempotency()
    {
        const long playerId = 9000000000601;
        string connectionString = GachaMySqlTestEnvironment.ReadConnectionString();
        await using MySqlConnection connection =
            await GachaMySqlTestEnvironment.OpenConnectionAsync(connectionString);
        await Cleanup(connection, playerId);
        try
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"INSERT INTO player(id,accountId,name) VALUES({playerId},0,'gem-test');" +
                $"INSERT INTO player_item(player_id,item_id,affix_id,quantity,is_on_use) VALUES" +
                $"({playerId},3001,1,1,0),({playerId},3001,2,1,0)," +
                $"({playerId},3001,3,1,0),({playerId},3001,1,1,0)," +
                $"({playerId},3007,14,1,0),({playerId},3001,4,1,0);");
            GachaMySqlTestEnvironment.InitializeServerServices(connectionString);
            ConfigureDeployedGems();
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = playerId };

            long[] ids = await ReadIds(connection, playerId);
            GM_ItemMgr.Instance.LoadBindingInventory(online);
            Assert.Empty(online.uItem.quantities);
            Assert.Equal(6, online.uGem.bindingRows.Length);
            GM_GemMgr.Instance.InvalidateComponent(playerId);
            Assert.Null(online.uGem.bindingRows);
            GM_ItemMgr.Instance.LoadBindingInventory(online);
            GemStateResult initial = GM_GemMgr.Instance.GetState(playerId);
            Assert.Equal(GemStatus.Success, initial.Status);
            Assert.Equal(6, initial.Instances.Count);
            Assert.Null(online.uGem.bindingRows);
            Assert.True(online.uGem.isLoaded);
            Assert.All(initial.Instances, gem => Assert.True(gem.InstanceUid > 0));
            Assert.Equal(5, initial.Instances.Count(gem => gem.ItemId == 3001 && gem.Rarity == 1));

            const string synthesisOperation = "10000000000000000000000000000001";
            GemSynthesisCommand synthesis = new()
            {
                PlayerId = playerId,
                InstanceUids = ids.Take(3).ToArray(),
                OperationId = synthesisOperation
            };
            GemOperationResult synthesized = GM_GemMgr.Instance.Synthesize(synthesis);
            Assert.Equal(GemStatus.Success, synthesized.Status);
            Assert.Equal(3007, synthesized.ResultGem.ItemId);
            Assert.Equal(2, synthesized.ResultGem.Rarity);
            Assert.False(online.uGem.isLoaded);
            Assert.Contains(GM_GemMgr.Instance.GetState(playerId).Instances,
                gem => gem.InstanceUid == synthesized.ResultGem.InstanceUid);

            GemOperationResult replay = GM_GemMgr.Instance.Synthesize(synthesis);
            Assert.Equal(GemStatus.Success, replay.Status);
            Assert.Equal(synthesized.ResultGem.InstanceUid, replay.ResultGem.InstanceUid);
            await using (var query = new MySqlCommand("SELECT item_changes_json FROM player_gem_operation " +
                $"WHERE player_id={playerId} AND operation_id='{synthesisOperation}'", connection))
            {
                var changes = System.Text.Json.JsonSerializer.Deserialize<ItemChangeSnapshot[]>(
                    Assert.IsType<string>(await query.ExecuteScalarAsync()));
                Assert.Equal(ids.Take(3).Select((uid, index) =>
                    new ItemChangeSnapshot(3001, 1, 0, uid, index + 1, 1, 1)),
                    changes.OrderBy(change => change.InstanceUid));
            }
            Assert.True(online.uGem.isLoaded);

            GemOperationResult conflict = GM_GemMgr.Instance.Synthesize(new GemSynthesisCommand
            {
                PlayerId = playerId,
                InstanceUids = ids.Skip(3).Take(3).ToArray(),
                OperationId = synthesisOperation
            });
            Assert.Equal(GemStatus.Conflict, conflict.Status);

            GemOperationResult firstSlot = GM_GemMgr.Instance.SetSlot(new GemSlotCommand
            {
                PlayerId = playerId,
                EquipType = 1,
                SlotIndex = 0,
                InstanceUid = ids[3],
                OperationId = "10000000000000000000000000000002"
            });
            Assert.Equal(GemStatus.Success, firstSlot.Status);
            Assert.False(online.uGem.isLoaded);
            var equipped = GM_GemMgr.Instance.GetState(playerId);
            Assert.Equal(ids[3], Assert.Single(equipped.Slots).InstanceUid);
            Assert.True(equipped.Instances.Single(gem => gem.InstanceUid == ids[3]).IsOnUse);

            // An equipped material must be rejected before the mixed-rarity check.
            var blocked = GM_GemMgr.Instance.Synthesize(new GemSynthesisCommand
            {
                PlayerId = playerId,
                InstanceUids = ids.Skip(3).Take(3).ToArray(),
                OperationId = Guid.NewGuid().ToString("N")
            });
            Assert.Equal(GemStatus.InUse, blocked.Status);
            Assert.Equal(ids[3], Assert.Single(GM_GemMgr.Instance.GetState(playerId).Slots).InstanceUid);

            GemOperationResult duplicateEffect = GM_GemMgr.Instance.SetSlot(new GemSlotCommand
            {
                PlayerId = playerId,
                EquipType = 1,
                SlotIndex = 1,
                InstanceUid = ids[4],
                OperationId = "10000000000000000000000000000003"
            });
            Assert.Equal(GemStatus.DuplicateEffect, duplicateEffect.Status);
            Assert.True(online.uGem.isLoaded);

            long[] existingIds = await ReadIds(connection, playerId);
            using (var db = DBService.Instance.GetGameInstance())
            {
                db.CurrentConnectionConfig.IsAutoCloseConnection = false;
                db.Ado.BeginTran();
                try
                {
                    db.Ado.ExecuteCommand("SET SESSION auto_increment_increment=3");
                    db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@playerId FOR UPDATE", new { playerId });
                    var initialGem = (Item)ExcelUtils.GetConfigData<Item>("3001");
                    Assert.Empty(GM_GemMgr.Instance.CreateRandomGemsLocked(db, playerId,
                        new[] { (initialGem, 200L) }, readInstances: false));
                    var grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId,
                        new Dictionary<int, long> { [3001] = 5, [3007] = 2, [10001] = 10, [10092] = 20 });
                    Assert.Equal(5, grant.Rewards[3001]);
                    Assert.Equal(2, grant.Rewards[3007]);
                    Assert.Equal(7, grant.Gems.Select(gem => gem.InstanceUid).Distinct().Count());
                    Assert.All(grant.Gems, gem => Assert.True(gem.AffixId > 0));
                    Assert.Equal(10, grant.Quantities[10001]);
                    Assert.Equal(20, grant.Quantities[10092]);
                    Assert.True(online.uGem.isLoaded);
                    db.Ado.CommitTran();
                    GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, grant.Quantities);
                    Assert.False(online.uGem.isLoaded);
                    var refreshed = GM_GemMgr.Instance.GetState(playerId);
                    Assert.All(grant.Gems, added => Assert.Contains(refreshed.Instances,
                        gem => gem.InstanceUid == added.InstanceUid));

                    long[] newIds = (await ReadIds(connection, playerId)).Except(existingIds).ToArray();
                    Assert.Equal(209, newIds.Length);
                    Assert.Equal(newIds.TakeLast(7), grant.Gems.Select(gem => gem.InstanceUid));
                    await using var ordinaryItems = new MySqlCommand(
                        $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id IN (10001,10092) ORDER BY item_id", connection);
                    await using var reader = await ordinaryItems.ExecuteReaderAsync();
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal(10, reader.GetInt64(0));
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal(20, reader.GetInt64(0));
                    Assert.False(await reader.ReadAsync());
                }
                finally
                {
                    // Restore the change before this connection returns to the pool.
                    db.Ado.ExecuteCommand("SET SESSION auto_increment_increment=DEFAULT");
                }
            }

            const long newAccountId = 9000000000602;
            var commandForCreation = new PlayerCreationCommand { Job = 1, Name = "initial-inventory-test" };
            var binding = GM_AccountEntityMgr.Instance.PreparePlayer(newAccountId, commandForCreation);
            var created = binding.Player;
            Assert.NotNull(created);
            try
            {
                Assert.NotNull(binding.Created);
                var newEntity = new Game.Datas.GMEntities.GM_PlayerEntity();
                newEntity.uPlayer.playerInfo = created;
                GM_EntityMgr.InitializeCreatedPlayer(newEntity, binding.Created);
                var repeat = GM_AccountEntityMgr.Instance.PreparePlayer(newAccountId, commandForCreation);
                Assert.Equal(created.id, repeat.Player.id);
                Assert.Null(repeat.Created);
                Assert.True(newEntity.uShop.isLoaded);
                Assert.Empty(newEntity.uShop.productStates);
                Assert.True(newEntity.uTask.KnownEmpty);
                Assert.Empty(newEntity.uTrapLayout.Placements);
                Assert.Empty(newEntity.uMonsterAtlas);
                Assert.True(newEntity.uGem.isLoaded);
                Assert.Empty(newEntity.uGem.slots);
                var gemIds = newEntity.uGem.instances.Keys.OrderBy(id => id).ToArray();
                GM_GemMgr.Instance.ReloadGemComponent(newEntity);
                Assert.Equal(gemIds, newEntity.uGem.instances.Keys.OrderBy(id => id));
                var initialItems = ExcelUtils.GetConfigDatas<BaseInventory>(nameof(BaseInventory))
                    .Where(row => ((Item)ExcelUtils.GetConfigData<Item>(row.ItemID)).type != 7)
                    .ToDictionary(row => int.Parse(row.ItemID), row => long.Parse(row.ItemCount));
                Assert.Equal(initialItems.Count, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                    $"SELECT JSON_LENGTH(initial_items_json,'$.Items') FROM player_initial_items_snapshot WHERE player_id={created.id}"));
                Assert.Equal(await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                    $"SELECT COUNT(*) FROM player_item WHERE player_id={created.id} AND affix_id IS NOT NULL"),
                    await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                        $"SELECT JSON_LENGTH(initial_items_json,'$.GemInstances') FROM player_initial_items_snapshot WHERE player_id={created.id}"));
                await using var command = new MySqlCommand(
                    $"SELECT item_id,quantity FROM player_item WHERE player_id={created.id} AND affix_id IS NULL", connection);
                await using var inventory = await command.ExecuteReaderAsync();
                var stored = new Dictionary<int, long>();
                while (await inventory.ReadAsync()) stored.Add(inventory.GetInt32(0), inventory.GetInt64(1));
                Assert.Equal(initialItems.OrderBy(item => item.Key), stored.OrderBy(item => item.Key));
                Assert.Equal(stored.OrderBy(item => item.Key), newEntity.uItem.quantities.OrderBy(item => item.Key));
            }
            finally
            {
                await Cleanup(connection, created.id);
            }
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            await Cleanup(connection, playerId);
        }
    }

    private static void ConfigureDeployedGems()
    {
        string previousDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = AppContext.BaseDirectory;
            GM_GemMgr.Instance.Configure(
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
                ExcelUtils.GetConfigDatas<GemID>(nameof(GemID)));
            ExcelUtils.GetConfigDatas<BaseInventory>(nameof(BaseInventory));
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }

    private static async Task<long[]> ReadIds(MySqlConnection connection, long playerId)
    {
        await using var command = new MySqlCommand(
            $"SELECT id FROM player_item WHERE player_id={playerId} ORDER BY id", connection);
        await using MySqlDataReader reader = await command.ExecuteReaderAsync();
        var ids = new List<long>();
        while (await reader.ReadAsync()) ids.Add(reader.GetInt64(0));
        return ids.ToArray();
    }

    private static System.Threading.Tasks.Task Cleanup(MySqlConnection connection, long playerId) =>
        GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
            $"DELETE FROM player_gem_operation WHERE player_id={playerId};" +
            $"DELETE FROM player_gem_slot WHERE player_id={playerId};" +
            $"DELETE FROM player_initial_items_snapshot WHERE player_id={playerId};" +
            $"DELETE FROM player_item WHERE player_id={playerId};" +
            $"DELETE FROM player WHERE id={playerId};");
}
