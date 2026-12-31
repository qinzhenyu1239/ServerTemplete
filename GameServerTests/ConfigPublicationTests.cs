using Game.Core.GM_Config;
using Game.Datas.Excels;
using System.Reflection;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

public class ConfigPublicationTests
{
    [Fact]
    public void EveryBundledSharedTableHasReadableClass()
    {
        var package = SharedPackage.FromDisk();
        var snapshot = new ConfigSnapshot(1, shared: package);
        var load = typeof(ConfigSnapshot).GetMethod("LoadShared", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (string name in package.Hashes.Keys)
        {
            var type = typeof(Item).Assembly.GetType("Game.Datas.Excels." + Path.GetFileNameWithoutExtension(name),
                throwOnError: true, ignoreCase: true)!;
            var fields = type.GetFields().Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.True(package.Columns[name].IsSubsetOf(fields), $"Missing fields in {name}");
            load.MakeGenericMethod(type).Invoke(snapshot, new object[] { new ConfigSnapshot(0) });
        }
    }

    internal static SharedPackage Change(SharedPackage source, string activity)
    {
        var files = new Dictionary<string,byte[]>(source.Files) { ["activity.json"] = Encoding.UTF8.GetBytes(activity) };
        return Repackage(source, files);
    }

    internal static SharedPackage Repackage(SharedPackage source, Dictionary<string, byte[]> files)
    {
        var tables = new SortedDictionary<string,string>(StringComparer.Ordinal);
        foreach (var pair in files)
            if (pair.Key != SharedPackage.Manifest) tables.Add(pair.Key, SharedPackage.Hash(pair.Value));
        string version = SharedPackage.Hash(Encoding.UTF8.GetBytes(string.Concat(tables.Select(x => $"{x.Key}:{x.Value}\n"))));
        files[SharedPackage.Manifest] = JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Tables = tables });
        return new SharedPackage(files, source);
    }

    internal static string Pack(Dictionary<string,byte[]> files)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                using var stream = zip.CreateEntry(file.Key).Open();
                stream.Write(file.Value);
            }
        return Convert.ToBase64String(output.ToArray());
    }

    [Fact]
    public void PreviewPublishRetryRollbackAndCrashRecovery()
    {
        string cwd = Directory.GetCurrentDirectory();
        var original = GM_ConfigMgr.Instance.Current;
        string temp = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string csv = Path.Combine(temp, "Configs", "Csvs");
            Directory.CreateDirectory(csv);
            foreach (var path in Directory.GetFiles("Configs/Csvs", "*.csv"))
                File.Copy(path, Path.Combine(csv, Path.GetFileName(path)));
            string shared = Directory.CreateDirectory(Path.Combine(temp, SharedPackage.DirectoryPath)).FullName;
            foreach (var path in Directory.GetFiles(SharedPackage.DirectoryPath, "*.json"))
                File.Copy(path, Path.Combine(shared, Path.GetFileName(path)));
            Directory.SetCurrentDirectory(temp);
            Game.GameServer.ReloadConfiguration();
            var mgr = GM_ConfigAdminMgr.Instance;
            var config = GM_ConfigMgr.Instance;
            var before = config.Current;
            string ReadTable(string name, string source = "")
            {
                var reply = JsonSerializer.SerializeToElement(mgr.Execute("GetConfigData",
                    new ConfigCommand(Name: name, Source: source)));
                Assert.Equal(name, reply.GetProperty("Name").GetString());
                return reply.GetProperty("Text").GetString()!;
            }
            Assert.Equal(before.Shared.Files["skill.json"], System.Text.Encoding.UTF8.GetBytes(ReadTable("skill.json")));
            Assert.True(Game.Entries.Modules.ConfigModule.Version(1, before.SharedVersion).matched);
            Assert.False(Game.Entries.Modules.ConfigModule.Version(1, "old").matched);
            Assert.False(Game.Entries.Modules.ConfigModule.Version(0, before.SharedVersion).matched);
            Assert.Equal(before.Shared.Counts["mission.json"], before.GetAll<Mission>().Count);
            Assert.NotNull(before.Get<Mission>(1));
            string file = Path.Combine(shared, "activity.json");
            var raw = File.ReadAllText(file);
            string id = Guid.NewGuid().ToString("N");
            ConfigCommand Upload(string text) => new(id, Package: Pack(Change(before.Shared, text).Files));
            var same = JsonSerializer.SerializeToElement(mgr.Execute("ValidateConfig",
                new ConfigCommand(Package: Pack(before.Shared.Files))));
            Assert.Empty(same.GetProperty("Changes").EnumerateArray());
            Assert.Equal(before.SharedVersion, same.GetProperty("TargetVersion").GetString());
            var bad = new Dictionary<string,byte[]>(before.Shared.Files);
            bad["../outside.json"] = "{}"u8.ToArray();
            Assert.Throws<InvalidDataException>(() => mgr.Execute("ValidateConfig", new ConfigCommand(Package: Pack(bad))));
            bad.Remove("../outside.json");
            bad.Remove("mission.json");
            Assert.Throws<InvalidDataException>(() => mgr.Execute("ValidateConfig", new ConfigCommand(Package: Pack(bad))));
            bad["mission.json"] = "{}"u8.ToArray();
            Assert.Throws<InvalidDataException>(() => mgr.Execute("ValidateConfig", new ConfigCommand(Package: Pack(bad))));
            ConfigCommand Preview(ConfigCommand cmd) => cmd with
            {
                Token = JsonSerializer.SerializeToElement(mgr.Execute("ValidateConfig", cmd)).GetProperty("Token").GetString()!
            };
            Assert.Throws<InvalidDataException>(() => Preview(Upload(raw.Replace("ActivityName", "BadHeader"))));
            var activities = JsonNode.Parse(raw)!;
            var data = JsonNode.Parse(before.Shared.Files["activity_data.json"])!;
            var missions = JsonNode.Parse(before.Shared.Files["mission.json"])!;
            ConfigCommand PreviewTasks()
            {
                var files = new Dictionary<string, byte[]>(before.Shared.Files)
                {
                    ["activity.json"] = JsonSerializer.SerializeToUtf8Bytes(activities),
                    ["activity_data.json"] = JsonSerializer.SerializeToUtf8Bytes(data),
                    ["mission.json"] = JsonSerializer.SerializeToUtf8Bytes(missions)
                };
                return Preview(new ConfigCommand(id, Package: Pack(Repackage(before.Shared, files).Files)));
            }
            activities["5"]!["Activity_ID"] = "1";
            activities["5"]!["Activity_Cycle"] = "1";
            missions["2201"]!["task_value"] = "4";
            missions["2201"]!["reward_item"] = "10003,75";
            var main = data["5"]!;
            main["Reward_Grades"] = "8";
            string tasks = main["Day_Task_IDS"]!.GetValue<string>();
            main["Day_Task_IDS"] = "2:" + tasks + "|3:1001";
            Assert.NotEmpty(PreviewTasks().Token);
            main["Day_Task_IDS"] = string.Join(",", tasks.Split(',').Where(x => x != "2201"));
            Assert.Contains("不能删除任务 2201", Assert.Throws<InvalidDataException>(() => PreviewTasks()).Message);
            Assert.Same(before, config.Current);
            ConfigCommand PreviewItem(string key, string value)
            {
                var items = System.Text.Json.Nodes.JsonNode.Parse(before.Shared.Files["item.json"]).AsObject();
                items.First().Value[key] = value;
                var files = new Dictionary<string, byte[]>(before.Shared.Files)
                {
                    ["item.json"] = JsonSerializer.SerializeToUtf8Bytes(items)
                };
                return Preview(new ConfigCommand(id, Package: Pack(Repackage(before.Shared, files).Files)));
            }
            Assert.NotEmpty(PreviewItem("ClientOnlyJumpTarget", "shop").Token);
            Assert.Throws<InvalidDataException>(() => PreviewItem("Quality", "invalid"));
            Assert.Same(before, config.Current);
            // A deployment may have unrelated edits on disk. Never publish them with a shared package.
            string originalCsv = File.ReadAllText(Path.Combine(csv, "MapConfig.csv"));
            File.WriteAllText(Path.Combine(csv, "MapConfig.csv"), "unrelated");
            var renamed = JsonNode.Parse(raw)!;
            renamed["2"]!["ActivityName"] = "Changed";
            var publish = Preview(Upload(renamed.ToJsonString()));
            Assert.Same(before, config.Current);
            Assert.Equal(raw, File.ReadAllText(file));
            Assert.Throws<InvalidDataException>(() => mgr.Execute("PublishConfig", publish with { Token = "" }));
            var competing = publish with { Operation = Guid.NewGuid().ToString("N") };
            var outcomes = new[] { publish, competing }.AsParallel().Select(command =>
            {
                try { return (Publication)mgr.Execute("PublishConfig", command); }
                catch (InvalidDataException) { return null; }
            }).ToArray();
            var result = Assert.Single(outcomes, x => x != null)!;
            id = result.Operation;
            publish = publish with { Operation = id };
            File.WriteAllText(Path.Combine(csv, "MapConfig.csv"), originalCsv);
            Assert.Single(result.Names);
            Assert.False(Game.Entries.Modules.ConfigModule.Version(1, before.SharedVersion).matched);
            Assert.True(Game.Entries.Modules.ConfigModule.Version(1, result.SharedVersion).matched);
            Assert.Same(before.GetAll<Item>(), config.GetAll<Item>());
            Assert.Same(before.GetAll<MapConfig>(), config.GetAll<MapConfig>());
            Assert.Same(before.GetAll<TrapGrid>(), config.GetAll<TrapGrid>());
            Assert.NotSame(before.GetAll<Activity>(), config.GetAll<Activity>());
            Assert.Equal(result.SharedVersion, SharedPackage.FromDisk().Version);
            Assert.Equal("Changed", config.Get<Activity>(2).ActivityName);
            Assert.Equal(raw, ReadTable("activity.json", id));
            Assert.Equal(File.ReadAllText(file), ReadTable("activity.json"));
            Assert.Equal(result.Version, ((Publication)mgr.Execute("PublishConfig", publish)).Version);
            Assert.Throws<InvalidDataException>(() => mgr.Execute("PublishConfig", publish with { Operation = Guid.NewGuid().ToString("N") }));
            var rollback = Preview(new(Guid.NewGuid().ToString("N"), id));
            var restored = (Publication)mgr.Execute("RollbackConfig", rollback);
            Assert.Equal(restored.Version, mgr.Recover());
            Assert.Equal(before.SharedVersion, config.Current.SharedVersion);
            Assert.Equal(raw, File.ReadAllText(file));
            Game.GameServer.ReloadConfiguration();
            Assert.Equal(before.Get<Activity>(2).ActivityName, config.Get<Activity>(2).ActivityName);
            File.WriteAllText(Path.Combine("ConfigHistory", id, "manifest.json"),
                JsonSerializer.Serialize(result with { Status = "pending" }));
            File.WriteAllText(file, "corrupt");
            mgr.Recover();
            Assert.Equal(raw, File.ReadAllText(file));

            const string optional = "publicationtest.json";
            var expanded = Repackage(before.Shared, new(before.Shared.Files) { [optional] = "{}"u8.ToArray() });
            foreach (var target in new[] { expanded, before.Shared })
            {
                var command = Preview(new(Guid.NewGuid().ToString("N"), Package: Pack(target.Files)));
                mgr.Execute("PublishConfig", command);
                Assert.Equal(target.Files.ContainsKey(optional), File.Exists(Path.Combine(shared, optional)));
                Assert.Equal(target.Version, SharedPackage.FromDisk().Version);
                Game.GameServer.ReloadConfiguration();
                Assert.Equal(target.Version, config.Current.SharedVersion);
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(cwd);
            typeof(GM_ConfigMgr).GetField("current", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(GM_ConfigMgr.Instance, original);
            Directory.Delete(temp, true);
        }
    }
}
