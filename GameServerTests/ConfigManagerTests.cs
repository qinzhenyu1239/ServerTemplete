using System.Reflection;
using Game.Core.GM_Config;
using Game.Core.GM_Tower;
using Game.Datas.Excels;
using Game.Entries.Modules;

public sealed class ConfigManagerTests
{
    [Fact]
    public void TableListAndIndexesShareRows()
    {
        var snapshot = new ConfigSnapshot(1);
        var all = snapshot.GetAll<SkillUpgrade>();
        var first = all.First();
        int id = int.Parse(first.SkillID);
        Assert.Same(all, snapshot.GetAll<SkillUpgrade>());
        Assert.Same(first, snapshot.Get<SkillUpgrade>(first.ID));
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
            string Read(Type t) => File.ReadAllText(Path.Combine("Configs", "Csvs", t.Name + ".csv"));
            using (manager.Pin())
            {
                await Task.Run(() => Game.GameServer.ReloadConfiguration(t => t == typeof(Activity)
                    ? Read(t).Replace("SevenActivity", "UpdatedActivity") : Read(t)));
                Assert.Same(before, manager.Current);
                Assert.Equal("SevenActivity", manager.Get<Activity>(2).ActivityName);
                Assert.Same(before.Tower, GM_TowerMgr.Instance.Configuration);
            }
            var after = manager.Current;
            Assert.Equal(before.Version + 1, after.Version);
            Assert.Equal("UpdatedActivity", manager.Get<Activity>(2).ActivityName);
            Assert.NotSame(before.Tasks, after.Tasks);
            Assert.NotSame(before.ActivityPointCycles, after.ActivityPointCycles);
            Assert.NotSame(before.Tower, GM_TowerMgr.Instance.Configuration);
            Assert.Throws<InvalidDataException>(() => Game.GameServer.ReloadConfiguration(t => t == typeof(Activity)
                ? throw new InvalidDataException("broken upload") : Read(t)));
            Assert.Same(after, manager.Current);

            var error = Assert.Throws<InvalidOperationException>(() => Game.GameServer.ReloadConfiguration(t =>
                t == typeof(Activity) ? Read(t).Replace(",2,2,101", ",2,1,101") : Read(t)));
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
