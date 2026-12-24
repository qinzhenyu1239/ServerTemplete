using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_BaseProgress;
using Game.Core.GM_PlayerProfile;
using Game.Core.GM_Tower;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using Game.Entries.Modules;
using GameServerTests.Gacha;

namespace GameServerTests.PlayerProfile;

public sealed class PlayerProfileUpdateTests
{
    [Fact]
    public void PartialUpdateValidationPreservesZeroAndClearSemantics()
    {
        Assert.True(new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar }, AvatarId = 0 }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Signature }, Signature = "" }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar, ProfileField.Title }, AvatarId = 4, TitleId = 1 }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar } }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar, ProfileField.Avatar }, AvatarId = 1 }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { (ProfileField)99 } }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = Array.Empty<ProfileField>() }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar }, AvatarId = -1 }.IsValid());
        Assert.True(PlayerProfileUpdate.ValidSignature(string.Concat(Enumerable.Repeat("🌟", 255))));
        Assert.False(PlayerProfileUpdate.ValidSignature(new string('a', 256)));
        Assert.False(PlayerProfileUpdate.ValidSignature("\ud800"));
        Assert.True(new PlayerProfileUpdate { Fields = new[] { ProfileField.Name }, Name = " 新名称 " }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Name }, Name = " " }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Name }, Name = new string('a', 129) }.IsValid());
        Assert.False(new PlayerProfileUpdate { Fields = new[] { ProfileField.Name }, Name = "🌟" }.IsValid());
        Assert.True(PlayerProfileUpdate.ValidSlots(new long[] { 9000000001, 0, 0, 0, 0, 0 }, 6));
        Assert.False(PlayerProfileUpdate.ValidSlots(new long[] { 1, 1, 0, 0, 0, 0 }, 6));
        Assert.False(PlayerProfileUpdate.ValidSlots(new long[] { -1, 0, 0, 0, 0, 0 }, 6));
        Assert.False(PlayerProfileUpdate.ValidSlots(new long[7], 6));
    }

    [Fact]
    public void ControllerModuleRejectsUnauthenticatedAndMalformedWrites()
    {
        Assert.Equal((int)Respones.AccountIsNotLogin,
            PlayerModule.Instance.HandlerUpdatePlayerBasicInfo(null, new ReqUpdatePlayerBasicInfo(), 1).status);
        var session = new IdSession { accountId = 1, playerId = 2 };
        Assert.Equal((int)Respones.InvalidParams, PlayerModule.Instance.HandlerUpdatePlayerBasicInfo(session,
            new ReqUpdatePlayerBasicInfo { updateFields = new[] { PlayerProfileField.Characters }, displayCharacterIds = "[0,0,0,0,0]" }, 2).status);
        Assert.Equal((int)Respones.InvalidParams, PlayerModule.Instance.HandlerUpdatePlayerBasicInfo(session, null, 2).status);
        foreach (string invalid in new[] { "bad-json", "{}", "[\"bad\"]", "null" })
            Assert.Equal((int)Respones.InvalidParams, PlayerModule.Instance.HandlerUpdatePlayerBasicInfo(session,
                new ReqUpdatePlayerBasicInfo { updateFields = new[] { PlayerProfileField.Characters }, displayCharacterIds = invalid }, 2).status);
    }

    [Fact]
    public void GoogleCodecPreservesNullableZeroJsonStringsAndLongIds()
    {
        Assert.Equal(93, (int)Cmd.eUpdatePlayerBasicInfoReq);
        Assert.Equal(94, (int)Cmd.eUpdatePlayerBasicInfoRes);
        var expected = new ReqUpdatePlayerBasicInfo
        {
            updateFields = new[] { PlayerProfileField.Avatar, PlayerProfileField.Characters, PlayerProfileField.Signature },
            avatarId = 0, signature = "", displayCharacterIds = "[9000000001,0,0,0,0,0]"
        };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(expected, stream, out var error), error);
        stream.Position = 0;
        var protobuf = Assert.IsType<ReqUpdatePlayerBasicInfo>(Framework.Core.Serializer.GoogleProtocolCodec.ReadPayload(typeof(ReqUpdatePlayerBasicInfo), stream));
        Assert.Equal(0, protobuf.avatarId); Assert.Null(protobuf.titleId);
        Assert.Equal(expected.displayCharacterIds, protobuf.displayCharacterIds);
        Assert.Equal(expected.updateFields, protobuf.updateFields); Assert.Equal("", protobuf.signature);
        using var packed = new MemoryStream();
        // Field 1 may also arrive in packed form.
        packed.Write(new byte[] { 10, 3, 1, 6, 7 });
        packed.Write(stream.ToArray().AsSpan(6));
        packed.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqUpdatePlayerBasicInfo), packed, out var decoded, out error), error);
        var actual = Assert.IsType<ReqUpdatePlayerBasicInfo>(decoded);
        Assert.Equal(expected.updateFields, actual.updateFields); Assert.Equal(expected.displayCharacterIds, actual.displayCharacterIds);
        Assert.Equal(0, actual.avatarId); Assert.Null(actual.titleId);
        var rename = new ReqUpdatePlayerBasicInfo { updateFields = new[] { PlayerProfileField.Name }, name = "新名称" };
        using var renameStream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(rename, renameStream, out error), error);
        Assert.Equal(new byte[] { 8, 8, 74 }, renameStream.ToArray().Take(3).ToArray());
        renameStream.Position = 0;
        var decodedRename = Assert.IsType<ReqUpdatePlayerBasicInfo>(Framework.Core.Serializer.GoogleProtocolCodec.ReadPayload(typeof(ReqUpdatePlayerBasicInfo), renameStream));
        Assert.Equal(rename.updateFields, decodedRename.updateFields);
        Assert.Equal(rename.name, decodedRename.name);
        using var packedRename = new MemoryStream();
        packedRename.Write(new byte[] { 10, 1, 8 });
        packedRename.Write(renameStream.ToArray().AsSpan(2));
        packedRename.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqUpdatePlayerBasicInfo), packedRename, out decoded, out error), error);
        Assert.Equal(rename.name, Assert.IsType<ReqUpdatePlayerBasicInfo>(decoded).name);

        using var response = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(new ResUpdatePlayerBasicInfo
        {
            status = (int)Respones.OK, playerId = 9000000002, avatarFrameId = 4, backgroundId = 5,
            displayAchievementIds = "[1,2,0,0,0,0,0]", displayCharacterIds = expected.displayCharacterIds
        }, response, out error), error);
        response.Position = 0;
        var updated = Assert.IsType<ResUpdatePlayerBasicInfo>(Framework.Core.Serializer.GoogleProtocolCodec.ReadPayload(typeof(ResUpdatePlayerBasicInfo), response));
        Assert.Equal(9000000002, updated.playerId); Assert.Equal(4, updated.avatarFrameId);
        Assert.Equal(expected.displayCharacterIds, updated.displayCharacterIds);
    }

    [Fact]
    public void CompatibilitySlotsAreIndependentAndRemovedWritesAreRejected()
    {
        GM_EntityMgr.Instance.Init();
        GM_BaseProgressMgr.Instance.Init();
        long id = 909123;
        var entity = new GM_PlayerEntity(); entity.uPlayer.playerInfo = new Player { id = id, accountId = 1, avatarId = 3, baseLevel = 1 };
        var players = (ConcurrentDictionary<long, GM_PlayerEntity>)typeof(GM_EntityMgr).GetField("players", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(GM_EntityMgr.Instance);
        players[id] = entity;
        try
        {
            var first = GM_PlayerProfileMgr.Instance.GetBasicInfo(id);
            Assert.Equal(0, first.Info.AvatarFrameId);
            Assert.Equal(new long[6], first.Info.DisplayCharacterIds);
            first.Info.DisplayAchievementIds[0] = 99;
            Assert.Equal(new int[7], GM_PlayerProfileMgr.Instance.GetBasicInfo(id).Info.DisplayAchievementIds);
            foreach (var field in Enum.GetValues<ProfileField>().Where(x => x != ProfileField.Avatar))
                Assert.Equal(PlayerProfileStatus.InvalidInput, GM_PlayerProfileMgr.Instance.UpdateBasicInfo(id, 1,
                    new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar, field }, AvatarId = 9 }).Status);
            Assert.Equal(3, entity.uPlayer.playerInfo.avatarId);
        }
        finally { players.TryRemove(id, out _); }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task ProfileReadsAndEditsLeaveSeasonInitializationToTowerQuery()
    {
        long id = Math.Abs(GachaMySqlTestEnvironment.PlayerId(991));
        string cs = GachaMySqlTestEnvironment.ReadConnectionString();
        await using var connection = await GachaMySqlTestEnvironment.OpenConnectionAsync(cs);
        GachaMySqlTestEnvironment.InitializeServerServices(cs);
        GM_BaseProgressMgr.Instance.Init();
        GM_AccountEntityMgr.Instance.Init();
        var field = typeof(GM_TowerMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic);
        var previous = GM_TowerMgr.Instance.Configuration;
        var now = DateTime.UtcNow;
        var season = new TowerSeasonDefinition
        {
            SeasonId = 2, OpenLevel = 1, StartUtc = now.AddDays(-1), EndUtc = now.AddDays(1)
        };
        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
            $"INSERT INTO player(id,accountId,name,avatarId,createTime,status,baseLevel) VALUES({id},{id},'before',1,1792000000,0,12)");
        try
        {
            field.SetValue(GM_TowerMgr.Instance, new TowerConfiguration
            {
                Seasons = new[] { season }, Stages = new Dictionary<int, TowerStageDefinition>()
            });
            var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
            entity.uPlayer.playerInfo = GM_AccountEntityMgr.Instance.GetPlayerById(id);
            var session = new IdSession { accountId = id, playerId = id };
            entity.uPlayer.s = session;
            ResGetPlayerBasicInfo QueryProfile() =>
                PlayerModule.Instance.HandlerGetPlayerBasicInfo(session, new ReqGetPlayerBasicInfo(), id);
            var manager = GM_PlayerProfileMgr.Instance;
            var rename = new PlayerProfileUpdate { Fields = new[] { ProfileField.Name }, Name = "after" };
            var avatar = new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar }, AvatarId = 4 };
            var cold = QueryProfile();
            Assert.Equal((int)Respones.OK, cold.status);
            Assert.Equal(0, cold.towerHighestFloor);
            Assert.Equal(0, cold.towerSeasonId);
            Assert.Equal("after", manager.UpdateBasicInfo(id, id, rename).Info.Name);
            Assert.False(entity.uTower.isLoaded);
            entity.uTower.isLoaded = true;
            entity.uTower.seasonId = 1;
            entity.uTower.progress = new TowerProgressSnapshot { SeasonId = 1, HighestFloor = 99 };
            Assert.Equal(0, QueryProfile().towerHighestFloor);
            var edited = manager.UpdateBasicInfo(id, id, avatar).Info;
            Assert.Equal(4, edited.AvatarId);
            Assert.Equal(0, edited.TowerHighestFloor);
            Assert.Equal(1, entity.uTower.seasonId);
            foreach (var table in new[] { "player_tower_progress", "player_tower_season_transition", "rank_settlement" })
                Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                    $"SELECT COUNT(*) FROM {table} WHERE player_id={id}"));

            // A returning player can have persisted progress before this session loads it.
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"INSERT INTO player_tower_progress(player_id,season_id,highest_floor,version,created_at,updated_at) " +
                $"VALUES({id},2,7,1,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))");
            entity.uTower.isLoaded = false;
            Assert.Equal(0, QueryProfile().towerHighestFloor);
            Assert.False(entity.uTower.isLoaded);
            var tower = TowerModule.Instance.HandlerGetProgress(session, new ReqGetTowerProgress(), id);
            Assert.Equal((int)Respones.OK, tower.status);
            Assert.Equal(7, tower.progress.highestFloor);
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                $"SELECT COUNT(*) FROM player_tower_season_transition WHERE player_id={id}"));
            var loaded = QueryProfile();
            Assert.Equal(2, loaded.towerSeasonId);
            Assert.Equal(7, loaded.towerHighestFloor);
            Assert.Equal(7, manager.UpdateBasicInfo(id, id, rename).Info.TowerHighestFloor);
        }
        finally
        {
            field.SetValue(GM_TowerMgr.Instance, previous);
            GM_EntityMgr.Instance.RemovePlayer(id);
            GM_AccountEntityMgr.Instance.Init();
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"DELETE FROM player_tower_season_transition WHERE player_id={id};" +
                $"DELETE FROM player_tower_progress WHERE player_id={id};DELETE FROM player WHERE id={id}");
        }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task AvatarWritePreservesDataChecksAccountAndSupportsRepeatedZero()
    {
        long id = Math.Abs(GachaMySqlTestEnvironment.PlayerId(990));
        // Exercise the zero-row result for an unchanged value, including an explicit avatar reset.
        string connectionString = new MySqlConnector.MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
        {
            UseAffectedRows = true
        }.ConnectionString;
        await using var connection = await GachaMySqlTestEnvironment.OpenConnectionAsync(connectionString);
        GachaMySqlTestEnvironment.InitializeServerServices(connectionString);
        GM_BaseProgressMgr.Instance.Init();
        GM_AccountEntityMgr.Instance.Init();
        try
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"INSERT INTO player(id,accountId,name,avatarId,createTime,status,baseLevel,mainStage,resonanceLevel) VALUES({id},{id},'profile-write-test',3,1792000000,0,12,23,34)");
            Player cached = GM_AccountEntityMgr.Instance.GetPlayerById(id);
            var command = new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar }, AvatarId = 0 };
            Assert.Equal(PlayerProfileStatus.NotFound, GM_PlayerProfileMgr.Instance.UpdateBasicInfo(id, id + 1, command).Status);
            Assert.Equal(3, cached.avatarId);
            Assert.Equal(PlayerProfileStatus.Success, GM_PlayerProfileMgr.Instance.UpdateBasicInfo(id, id, command).Status);
            Assert.Equal(PlayerProfileStatus.Success, GM_PlayerProfileMgr.Instance.UpdateBasicInfo(id, id, command).Status);
            Assert.Same(cached, GM_AccountEntityMgr.Instance.GetPlayerById(id));
            Assert.Equal(0, cached.avatarId);
            Assert.Equal("profile-write-test", cached.name);
            Assert.Equal(1792000000, cached.createTime);
            Assert.Equal(12, GM_PlayerProfileMgr.Instance.GetBasicInfo(id).Info.BaseLevel);
            Assert.Equal(23, GM_PlayerProfileMgr.Instance.GetBasicInfo(id).Info.MainStage);
            Assert.Equal(34, GM_PlayerProfileMgr.Instance.GetBasicInfo(id).Info.ResonanceLevel);
            Assert.Equal(0, GM_PlayerProfileMgr.Instance.GetBasicInfo(id).Info.TowerHighestFloor);
            Assert.Equal(PlayerProfileStatus.InvalidInput, GM_PlayerProfileMgr.Instance.UpdateBasicInfo(id, id,
                new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar, ProfileField.Signature }, AvatarId = 99, Signature = "x" }).Status);
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(connection, $"SELECT avatarId FROM player WHERE id={id}"));
            var session = new IdSession { accountId = id, playerId = id };
            var rename = new ReqUpdatePlayerBasicInfo { updateFields = new[] { PlayerProfileField.Name }, name = " 新名称 " };
            Assert.Equal((int)Respones.PlayerIsNotExist,
                PlayerModule.Instance.HandlerUpdatePlayerBasicInfo(new IdSession { accountId = id + 1, playerId = id }, rename, id).status);
            var renamed = PlayerModule.Instance.HandlerUpdatePlayerBasicInfo(session, rename, id);
            Assert.Equal((int)Respones.OK, renamed.status);
            Assert.Equal(id, renamed.playerId);
            Assert.Equal("新名称", renamed.name);
            Assert.Equal("新名称", cached.name);
            Assert.Equal(0, cached.avatarId);
            Assert.Equal("新名称",
                PlayerModule.Instance.HandlerGetPlayerBasicInfo(session, new ReqGetPlayerBasicInfo(), id).name);
            GM_AccountEntityMgr.Instance.Init();
            Assert.Equal("新名称", GM_AccountEntityMgr.Instance.GetPlayerById(id).name);
            var manager = GM_PlayerProfileMgr.Instance;
            var cachedAfterReload = GM_AccountEntityMgr.Instance.GetPlayerById(id);
            var sameName = new PlayerProfileUpdate { Fields = new[] { ProfileField.Name }, Name = " 新名称 " };
            Assert.Equal(PlayerProfileStatus.Success, manager.UpdateBasicInfo(id, id, sameName).Status);
            // The cache still matches the request, but the database now needs a real update.
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"UPDATE player SET name='external-change' WHERE id={id}");
            Assert.Equal(PlayerProfileStatus.Success, manager.UpdateBasicInfo(id, id, sameName).Status);
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                $"SELECT COUNT(*) FROM player WHERE id={id} AND name='新名称'"));
            // A cached account can lose ownership. Neither repeated nor changed values may bypass the SQL predicate.
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"UPDATE player SET accountId={id + 1} WHERE id={id}");
            Assert.Equal(PlayerProfileStatus.NotFound, manager.UpdateBasicInfo(id, id, sameName).Status);
            var change = new PlayerProfileUpdate { Fields = new[] { ProfileField.Avatar }, AvatarId = 9 };
            Assert.Equal(PlayerProfileStatus.NotFound, manager.UpdateBasicInfo(id, id, change).Status);
            Assert.Equal(0, cachedAfterReload.avatarId);
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                $"SELECT avatarId FROM player WHERE id={id}"));
        }
        finally
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, $"DELETE FROM player WHERE id={id}");
            GM_AccountEntityMgr.Instance.Init();
        }
    }
}
