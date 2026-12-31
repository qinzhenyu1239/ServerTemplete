using System.Reflection;
using Game.Core.GM_Config;
using Game.Core.GM_Tower;
using Game.Datas.Excels;
using Game.Entries.Modules;

public sealed class ConfigManagerTests
{
    [Fact]
    public void ModulesBuildFromPreloadedTablesOnly()
    {
        var manager = GM_ConfigMgr.Instance;
        var reads = new HashSet<Type>();
        bool buildingModules = false;
        string Read(Type type)
        {
            Assert.False(buildingModules);
            Assert.True(reads.Add(type), $"Duplicate CSV read for {type.Name}");
            return File.ReadAllText(Path.Combine("Configs", "Csvs", type.Name + ".csv"));
        }

        manager.Build(() =>
        {
            buildingModules = true;
            Assert.True(manager.Current.HasTable<ResonanceLv>());
            Assert.True(manager.Current.HasTable<ElementalReaction>());
            Assert.All(manager.GetAll<ElementalReaction>(), row =>
                Assert.Same(row, manager.Get<ElementalReaction>(int.Parse(row.ID))));
            var talents = manager.GetAll<TalentTree>();
            Game.GameServer.BuildModuleConfigurations();
            Assert.Same(talents, manager.GetAll<TalentTree>());
            var error = Assert.Throws<InvalidOperationException>(() => manager.GetAll<ConfigManagerTests>());
            Assert.Contains("LoadTables", error.Message);
        }, Read, publish: false, beforeCommit: null);
    }

    [Fact]
    public void TableListAndIndexesShareRows()
    {
        var manager = GM_ConfigMgr.Instance;
        var live = manager.Current;
        var snapshot = manager.Build(Game.GameServer.BuildModuleConfigurations, null, publish: false, beforeCommit: null);
        Assert.Same(live, manager.Current);
        Assert.NotEmpty(snapshot.ResonanceThresholds);
        var initial = snapshot.GetAll<BaseInventory>();
        Assert.NotEmpty(initial);
        Assert.Equal(initial.Count, snapshot.InitialInventory.Count);
        foreach (var row in initial)
        {
            var entry = Assert.Single(snapshot.InitialInventory, item => item.Definition.id == int.Parse(row.ItemID));
            Assert.Same(snapshot.Get<Item>(row.ItemID), entry.Definition);
            Assert.Equal(long.Parse(row.ItemCount), entry.Quantity);
        }
        var talent = snapshot.GetAll<TalentTree>().First();
        Assert.Equal(talent.Name, snapshot.Talents.GetSeason(int.Parse(talent.Season))[int.Parse(talent.TalentID)].Name);
        var atlas = snapshot.GetAll<MonsterAtlas>().First();
        Assert.Equal(atlas.Name_cn, snapshot.MonsterAtlas.Names[int.Parse(atlas.ID)]);
        var trap = snapshot.GetAll<Trap>().First();
        int trapId = int.Parse(trap.TrapID);
        Assert.Same(snapshot.Traps.RowsById[trapId], snapshot.GetGroup<Trap>(trapId));
        Assert.Same(trap, snapshot.Get<Trap>(trapId, int.Parse(trap.Level)));

        var all = snapshot.GetAll<SkillUpgrade>();
        var first = all.First();
        int id = int.Parse(first.SkillID);
        Assert.Same(all, snapshot.GetAll<SkillUpgrade>());
        Assert.Same(first, snapshot.Get<SkillUpgrade>(first.ID));
        Assert.Same(snapshot.SkillUpgrades.RowsById[id], snapshot.GetGroup<SkillUpgrade>(id));
        Assert.Same(first, snapshot.GetGroup<SkillUpgrade>(id).First());
        Assert.Same(first, snapshot.Get<SkillUpgrade>(id, int.Parse(first.Level)));
        Assert.Empty(snapshot.GetGroup<SkillUpgrade>(-1));
    }

    [Fact]
    public async Task ReloadPublishesTogetherAndKeepsInFlightRequestsOnTheirVersion()
    {
        var manager = GM_ConfigMgr.Instance;
        var original = manager.Current;
        try
        {
            Game.GameServer.ReloadConfiguration();
            var before = manager.Current;
            Assert.NotNull(before.Tasks);
            Assert.NotEmpty(before.Products);
            Assert.NotEmpty(before.ActivityPointCycles);
            Assert.Same(before.Tower, GM_TowerMgr.Instance.Configuration);
            Assert.NotEmpty(ServerZoneModule.Instance.HandlerPullServerZone());
            var raw = System.Text.Encoding.UTF8.GetString(before.Shared.Files["activity.json"]);
            void Publish(string text) => manager.Build(Game.GameServer.BuildModuleConfigurations, null, true, null,
                package: ConfigPublicationTests.Change(before.Shared, text));
            using (manager.Pin())
            {
                var renamed = System.Text.Json.Nodes.JsonNode.Parse(raw)!;
                renamed["2"]!["ActivityName"] = "UpdatedActivity";
                await Task.Run(() => Publish(renamed.ToJsonString()));
                Assert.Same(before, manager.Current);
                Assert.Equal(before.Get<Activity>(2).ActivityName, manager.Get<Activity>(2).ActivityName);
                Assert.Same(before.Tower, GM_TowerMgr.Instance.Configuration);
            }
            var after = manager.Current;
            Assert.Equal(before.Version + 1, after.Version);
            Assert.Equal("UpdatedActivity", manager.Get<Activity>(2).ActivityName);
            Assert.NotSame(before.Tasks, after.Tasks);
            Assert.NotSame(before.SkillUpgrades.RowsById, after.SkillUpgrades.RowsById);
            Assert.NotEqual(before.SharedVersion, after.SharedVersion);
            Assert.NotSame(before.ActivityPointCycles, after.ActivityPointCycles);
            Assert.NotSame(before.Tower, GM_TowerMgr.Instance.Configuration);
            Assert.Throws<InvalidDataException>(() => Publish(raw.Replace("ActivityName", "BadHeader")));
            Assert.Same(after, manager.Current);

            var error = Assert.Throws<InvalidOperationException>(() =>
                Publish(raw.Replace("\"Activity_Priority\": \"2\"", "\"Activity_Priority\": \"1\"")));
            Assert.Contains("duplicate Activity_Priority", error.Message);
            Assert.Same(after, manager.Current);
            Assert.Same(after.Tower, GM_TowerMgr.Instance.Configuration);
        }
        finally
        {
            typeof(GM_ConfigMgr).GetField("current", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(manager, original);
        }
    }
}
