using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Gem;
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

            long[] ids = await ReadIds(connection, playerId);
            GemStateResult initial = GM_GemMgr.Instance.GetState(playerId);
            Assert.Equal(GemStatus.Success, initial.Status);
            Assert.Equal(6, initial.Instances.Count);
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

            GemOperationResult replay = GM_GemMgr.Instance.Synthesize(synthesis);
            Assert.Equal(GemStatus.Success, replay.Status);
            Assert.Equal(synthesized.ResultGem.InstanceUid, replay.ResultGem.InstanceUid);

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

            GemOperationResult duplicateEffect = GM_GemMgr.Instance.SetSlot(new GemSlotCommand
            {
                PlayerId = playerId,
                EquipType = 1,
                SlotIndex = 1,
                InstanceUid = ids[4],
                OperationId = "10000000000000000000000000000003"
            });
            Assert.Equal(GemStatus.DuplicateEffect, duplicateEffect.Status);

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
            $"DELETE FROM player_item WHERE player_id={playerId};" +
            $"DELETE FROM player WHERE id={playerId};");
}
