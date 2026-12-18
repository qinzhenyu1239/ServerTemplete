using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.GM_ServerAdmin;
using Game.Datas.Excels;
using Game.Datas.Messages;
using static Game.Core.GM_Config.SharedPackage;

namespace Game.Core.GM_Config;

internal sealed class GM_ConfigAdminMgr
{
    internal static readonly GM_ConfigAdminMgr Instance = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly GM_ConfigMgr Config = GM_ConfigMgr.Instance;
    private const string History = "ConfigHistory";
    private static string DirectoryFor(string id) => Guid.TryParseExact(id, "N", out var guid)
        ? Path.Combine(History, guid.ToString("N")) : throw new InvalidDataException("操作编号无效");
    private static string Manifest(string id) => Path.Combine(DirectoryFor(id), "manifest.json");
    private static Publication Find(string id) => File.Exists(Manifest(id))
        ? JsonSerializer.Deserialize<Publication>(File.ReadAllText(Manifest(id))) : null;
    internal bool Verify(string route, int zone, string payload, long timestamp, string nonce, string signature) =>
        zone > 0 && zone == GM_ServerAdminMgr.Instance.Current?.ServerId &&
        HttpAdminAuth.Instance.Verify(route, FormattableString.Invariant($"{zone}\n{payload}"), timestamp, nonce, signature);

    // A pending manifest is durable before any formal file changes. Recovery is repeatable.
    private static void Replace(string path, byte[] content)
    {
        string temp = path + ".publishing";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(content);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }

    private static void Save(Publication entry) => Replace(Manifest(entry.Operation), JsonSerializer.SerializeToUtf8Bytes(entry));

    internal long Recover()
    {
        lock (Config.Publication)
        {
            long version = 1;
            if (!Directory.Exists(History)) return version;
            foreach (var dir in Directory.EnumerateDirectories(History))
            {
                string id = Path.GetFileName(dir);
                if (!Guid.TryParseExact(id, "N", out _) || Find(id) is not { } entry) continue;
                if (entry.Status == "success") version = Math.Max(version, entry.Version);
                if (entry.Status != "pending") continue;
                if (entry.SharedVersion == null)
                    throw new InvalidDataException("请先使用旧版服务端恢复未完成的 CSV 发布");
                Install(ReadBackup(id));
                Save(entry with { Status = "failed" });
            }
            return version;
        }
    }

    private static SharedPackage ReadBackup(string id)
    {
        var files = Directory.EnumerateFiles(Path.Combine(DirectoryFor(id), "Shared"), "*.json")
            .ToDictionary(p => Path.GetFileName(p), File.ReadAllBytes);
        return new SharedPackage(files, Config.Live.Shared);
    }

    private static SharedPackage Backup(string id) =>
        Find(id) is { Status: "success", SharedVersion: not null } ? ReadBackup(id) :
            throw new InvalidDataException("没有可用的完整 JSON 备份");

    private static void Install(SharedPackage target, SharedPackage previous = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        foreach (var pair in target.Hashes)
            if (previous?.Hashes.GetValueOrDefault(pair.Key) != pair.Value)
                Replace(PathFor(pair.Key), target.Files[pair.Key]);
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json"))
        {
            var name = CheckName(Path.GetFileName(path));
            if (!target.Files.ContainsKey(name)) File.Delete(PathFor(name));
        }
        Replace(PathFor(SharedPackage.Manifest), target.Files[SharedPackage.Manifest]);
    }

    private static void Commit(Publication entry, SharedPackage current, SharedPackage target)
    {
        string dir = Path.Combine(DirectoryFor(entry.Operation), "Shared");
        Directory.CreateDirectory(dir);
        foreach (var file in current.Files) Replace(Path.Combine(dir, file.Key), file.Value);
        Save(entry with { Status = "pending" });
        try
        {
            Install(target, current);
            Save(entry);
        }
        catch { Instance.Recover(); throw; }
    }

    internal object Execute(string route, ConfigCommand cmd)
    {
        lock (Config.Publication)
        {
            if (route is not ("GetConfigOperation" or "GetConfigList" or "GetConfigData" or "ValidateConfig"
                or "PublishConfig" or "RollbackConfig")) throw new InvalidDataException("未知操作");
            var live = Config.Live;
            var current = live.Shared;
            if (route == "GetConfigOperation") return Find(cmd.Operation) ?? throw new InvalidDataException("尚无执行记录");
            if (route == "GetConfigList")
                return current.Hashes.OrderBy(x => x.Key).Select(x => new { Name = x.Key, Version = live.Version,
                    SharedVersion = current.Version, Digest = x.Value, Rows = current.Counts[x.Key],
                    Updated = File.GetLastWriteTimeUtc(PathFor(x.Key)) }).ToArray();
            if (route == "GetConfigData")
            {
                var name = CheckName(cmd.Name);
                var package = string.IsNullOrEmpty(cmd.Source) ? current : Backup(cmd.Source);
                if (!package.Files.TryGetValue(name, out var bytes)) throw new InvalidDataException("该版本不包含此表");
                return new { Name = name, Text = Utf8.GetString(bytes) };
            }

            bool publish = route != "ValidateConfig";
            bool rollback = !string.IsNullOrEmpty(cmd.Source);
            if (publish && (route == "RollbackConfig") != rollback) throw new InvalidDataException("操作类型错误");
            var target = rollback ? Backup(cmd.Source) : SharedPackage.Unpack(cmd.Package, current);
            string payload = Hash(Utf8.GetBytes($"{cmd.Source}\n{target.Version}"));
            if (publish && Find(cmd.Operation) is { } prior)
            {
                if (prior.Token != cmd.Token || !prior.Token.EndsWith(payload, StringComparison.Ordinal))
                    throw new InvalidDataException("操作编号已被其他内容使用");
                return prior;
            }
            string token = Hash(Utf8.GetBytes($"{live.Version}\n{current.Version}")) + payload;
            if (publish && cmd.Token != token) throw new InvalidDataException("配置已变化，请重新预览");
            if (FromDisk(current).Version != current.Version) throw new InvalidDataException("磁盘配置已变化，请先核对正式文件");
            if (target.Version == current.Version)
            {
                if (publish) throw new InvalidDataException("配置没有变化");
                return new { Token = "", CurrentVersion = current.Version, TargetVersion = target.Version,
                    Total = target.Hashes.Count, Changes = Array.Empty<ConfigPreview>() };
            }
            var names = current.Hashes.Keys.Union(target.Hashes.Keys)
                .Where(n => current.Hashes.GetValueOrDefault(n) != target.Hashes.GetValueOrDefault(n))
                .OrderBy(n => n, StringComparer.Ordinal).ToArray();
            var entry = new Publication(cmd.Operation, token, live.Version + 1, cmd.Operation, names, "success", target.Version);
            Config.Build(GameServer.BuildModuleConfigurations, null, publish, next =>
            {
                Validate(live, next);
                if (publish) Commit(entry, current, target);
            }, package: target);
            if (!publish) return new { Token = token, CurrentVersion = current.Version, TargetVersion = target.Version,
                Total = target.Hashes.Count, Changes = names.Select(n => Compare(n, current, target)).ToArray() };
            foreach (var session in SessionMgr.Instance.OnlineSessions())
            {
                try { MessagePusher.PushMessage(session, new ResConfigChanged { version = target.Version }, session.playerId); }
                catch (Exception ex) { NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Config notification failed"); }
            }
            return entry;
        }
    }

    private static ConfigPreview Compare(string name, SharedPackage before, SharedPackage after)
    {
        static Dictionary<string,JsonElement> Rows(byte[] data) => data == null ? new() :
            JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(data);
        var a = Rows(before.Files.GetValueOrDefault(name));
        var b = Rows(after.Files.GetValueOrDefault(name));
        int added = 0, modified = 0, removed = 0;
        var list = new List<ConfigChange>();
        foreach (var key in a.Keys.Union(b.Keys))
        {
            bool old = a.TryGetValue(key, out var left), exists = b.TryGetValue(key, out var right);
            if (!old) added++;
            else if (!exists) removed++;
            else if (left.GetRawText() == right.GetRawText()) continue;
            else modified++;
            if (list.Count >= 5) continue;
            var fields = new HashSet<string>();
            if (old) foreach (var field in left.EnumerateObject()) fields.Add(field.Name);
            if (exists) foreach (var field in right.EnumerateObject()) fields.Add(field.Name);
            foreach (string field in fields)
            {
                string prior = old && left.TryGetProperty(field, out var x) ? x.GetRawText() : null;
                string next = exists && right.TryGetProperty(field, out var y) ? y.GetRawText() : null;
                if (prior == next) continue;
                static string Sample(string text) => text?.Length > 150 ? text[..150] + "…" : text;
                list.Add(new(key, field, Sample(prior), Sample(next)));
                if (list.Count == 5) break;
            }
        }
        return new(name, added, modified, removed, list);
    }

    private static void Validate(ConfigSnapshot live, ConfigSnapshot next)
    {
        foreach (var a in next.Tasks.Activities)
            if (a.StartsAt >= a.EndsAt || a.OpenHours < 0 || a.OpenLevel < 0 ||
                next.Get<Activity>(a.Id).Activity_Switch is not ("0" or "1"))
                throw new InvalidDataException($"活动 {a.Id} 开放条件或起止时间错误");
        foreach (var row in next.GetAll<SevenIntegral>())
            if (next.Get<Item>(row.ItemID) == null || string.IsNullOrWhiteSpace(row.Activity_Reward))
                throw new InvalidDataException($"积分档位 {row.ID} 道具或奖励无效");
        foreach (var row in next.GetAll<Activity_Data>())
        {
            if (!int.TryParse(row.Activity_DataID, out int key) || key <= 0)
                throw new InvalidDataException($"活动数据 {row.ID} 关联编号无效");
            var grades = row.Reward_Grades.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (grades.Distinct().Count() != grades.Length || grades.Any(x => next.Get<SevenIntegral>(x) == null))
                throw new InvalidDataException($"活动数据 {row.ID} 积分档位重复或不存在");
            foreach (string day in row.Day_Task_IDS.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = day.Split(':');
                if (parts.Length > 2 || (parts.Length == 2 && (!int.TryParse(parts[0], out int d) || d <= 0)) ||
                    parts[^1].Split(',').Any(id => next.Get<Mission>(id.Trim()) == null))
                    throw new InvalidDataException($"活动数据 {row.ID} 任务或天数无效");
            }
        }
        var now = DateTime.UtcNow;
        foreach (var a in live.Tasks.Activities.Where(x => x.Enabled && x.StartsAt <= now && now < x.EndsAt))
        {
            var b = next.Tasks.Activities.SingleOrDefault(x => x.Id == a.Id);
            if (b == null || a.Type != b.Type || a.Cycle != b.Cycle || !a.Days.OrderBy(x => x.Key).SequenceEqual(b.Days.OrderBy(x => x.Key)) ||
                JsonSerializer.Serialize(a.Rewards) != JsonSerializer.Serialize(b.Rewards))
                throw new InvalidDataException($"已开放活动 {a.Id} 不能删除或变更周期、任务和积分奖励");
            foreach (int id in a.Days.Keys)
            {
                var old = live.Get<Mission>(id);
                var row = next.Get<Mission>(id);
                if (row == null || old == null || (old.Task_Type, old.task_value, old.reward_item) != (row.Task_Type, row.task_value, row.reward_item))
                    throw new InvalidDataException($"已开放活动 {a.Id} 的任务 {id} 条件或奖励不能修改");
            }
        }
    }
}
