using System.Text.Json;
using Framework.Core.Net;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Equipment;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_PlayerAdmin;
using Game.Datas.DBEntities;
using Game.Datas.Messages;
using Game.Entries.Modules;
using GameServerTests.Gacha;

namespace GameServerTests;

public sealed class PlayerAdminTests
{
    [Fact]
    public async Task InvalidOrUnsignedRequestsNeverReachStorage()
    {
        var module = PlayerAdminModule.Instance;
        Assert.Contains("invalid", await module.SearchPlayer(null));
        Assert.Contains("invalid", await module.GetPlayerSkills(new ReqAdminGetPlayerSkills { playerId = 1, page = 0 }));
        Assert.Contains("unauthorized", await module.GetPlayerBasicInfo(
            new ReqAdminGetPlayerBasicInfo { serverId = 5, playerId = 7 }));
        Assert.Contains("unauthorized", await module.SearchPlayer(
            new ReqAdminSearchPlayer { serverId = 5, mode = 4, keyword = "测试", page = 1 }));
        Assert.Contains("invalid", await module.SearchPlayer(
            new ReqAdminSearchPlayer { serverId = 5, mode = 3, keyword = "username", page = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GM_PlayerAdminMgr().SearchPlayer(3, "username", 1));
    }

    [Fact]
    public void BasicInfoUsesTheOnlineRoleAndLeavesAccountFieldsToLogin()
    {
        var previous = GM_EntityMgr.Instance;
        try
        {
            GM_EntityMgr.Instance = new GM_EntityMgr();
            GM_EntityMgr.Instance.Init();
            const long id = 120707736550785025;
            var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
            entity.uPlayer.playerInfo = new Player { id = id, accountId = 4321, name = "角色", status = 2 };
            var result = JsonSerializer.SerializeToElement(new GM_PlayerAdminMgr().GetPlayerBasicInfo(id));
            Assert.Equal(id, result.GetProperty("playerId").GetInt64());
            Assert.Equal(4321, result.GetProperty("accountId").GetInt64());
            Assert.Equal(2, result.GetProperty("playerStatus").GetInt32());
            foreach (string field in new[] { "accountName", "accountStatus", "guest" })
                Assert.False(result.TryGetProperty(field, out _));
        }
        finally { GM_EntityMgr.Instance = previous; }
    }

    [Fact]
    public void OnlyTheBoundActivePlayerIsOnline()
    {
        var sessions = new SessionMgr();
        var channel = new DotNetty.Transport.Channels.Embedded.EmbeddedChannel();
        try
        {
            var session = sessions.CreateIdSession(channel);
            session.playerId = 41;
            sessions.BindAuthenticatedAccount(session, 7, "test");
            Assert.True(sessions.IsPlayerOnline(7, 41));
            Assert.False(sessions.IsPlayerOnline(7, 42));
            Assert.False(sessions.IsPlayerOnline(8, 41));
            sessions.UnbindAuthenticatedAccount(session);
            Assert.False(sessions.IsPlayerOnline(7, 41));
        }
        finally { channel.FinishAndReleaseAll(); }
    }

    [Fact]
    public void CachedEquipmentAndAtlasAreReadWithoutFillingSlotsOrMarkingEntries()
    {
        var config = GM_ConfigMgr.Instance;
        using var scope = config.Use(config.Build(MonsterAtlasModule.Instance.Init, null, publish: false, beforeCommit: null));
        var previous = GM_EntityMgr.Instance;
        try
        {
            GM_EntityMgr.Instance = new GM_EntityMgr();
            GM_EntityMgr.Instance.Init();
            const long id = 120707736550785024;
            var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
            entity.uPlayer.playerInfo = new Player { id = id, baseLevel = 31 };
            entity.uEquipment.isLoaded = true;
            entity.uEquipment.slots = new()
            {
                [2] = new EquipmentSlotSnapshot { SlotType = 2, SlotLevel = 7, EquippedItemId = 999999 }
            };
            entity.uMonsterAtlas = new[] { new MonsterAtlasEntry(999999, 1711111111, true) };
            var manager = new GM_PlayerAdminMgr();
            var equipment = JsonSerializer.SerializeToElement(manager.GetPlayerEquipment(id)).GetProperty("rows");
            Assert.Equal(6, equipment.GetArrayLength());
            Assert.Equal(0, equipment[0].GetProperty("level").GetInt32());
            Assert.Equal(7, equipment[1].GetProperty("level").GetInt32());
            Assert.Equal(999999, equipment[1].GetProperty("itemId").GetInt32());
            Assert.Single(entity.uEquipment.slots);
            var unlocked = JsonSerializer.SerializeToElement(manager.GetPlayerAtlas(id, 1, 1));
            Assert.Equal(1, unlocked.GetProperty("unlocked").GetInt32());
            Assert.Equal(1, unlocked.GetProperty("rows").GetArrayLength());
            var locked = JsonSerializer.SerializeToElement(manager.GetPlayerAtlas(id, 2, 1));
            Assert.All(locked.GetProperty("rows").EnumerateArray(),
                r => Assert.Equal(JsonValueKind.Null, r.GetProperty("unlocked").ValueKind));
            Assert.True(entity.uMonsterAtlas[0].HasNew);
        }
        finally { GM_EntityMgr.Instance = previous; }
    }
}
