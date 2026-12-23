using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Game.Core.GM_Config;

internal sealed class SharedPackage
{
    internal const string Manifest = "ConfigVersion.json";
    internal const string DirectoryPath = "Configs/Shared";
    internal const int MaxBytes = 64 * 1024 * 1024;
    internal const int MaxArchive = 8 * 1024 * 1024;
    internal string Version { get; }
    internal readonly Dictionary<string, byte[]> Files;
    internal readonly Dictionary<string, string> Hashes = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, HashSet<string>> Columns = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, HashSet<string>> CommonColumns = new(StringComparer.Ordinal);
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static string CheckName(string name) =>
        name == Manifest || (name is { Length: <= 128 } && Regex.IsMatch(name, @"\A[a-z0-9_]+\.json\z"))
        ? name : throw new InvalidDataException($"无效的配置文件名 {name}");

    internal static string PathFor(string name) => Path.Combine(DirectoryPath, CheckName(name));

    internal static SharedPackage FromDisk(SharedPackage previous = null) =>
        new(Directory.EnumerateFiles(DirectoryPath, "*.json").ToDictionary(p => Path.GetFileName(p), File.ReadAllBytes), previous);

    internal static SharedPackage Unpack(string encoded, SharedPackage previous)
    {
        if (string.IsNullOrEmpty(encoded)) throw new InvalidDataException("请选择完整的 output 文件夹");
        var data = Convert.FromBase64String(encoded);
        if (data.Length > MaxArchive) throw new InvalidDataException("配置压缩包超过 8 MiB");
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long remaining = MaxBytes;
        foreach (var entry in zip.Entries)
        {
            string name = CheckName(entry.FullName);
            if (files.Count >= 1024 || entry.Length <= 0 || entry.Length > remaining || files.ContainsKey(name))
                throw new InvalidDataException($"配置重复、为空或超限 {name}");
            remaining -= entry.Length;
            using var stream = entry.Open();
            var bytes = new byte[(int)entry.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException($"文件长度错误 {name}");
            files.Add(name, bytes);
        }
        return new SharedPackage(files, previous);
    }

    internal SharedPackage(Dictionary<string,byte[]> files, SharedPackage previous = null)
    {
        Files = files;
        if (!files.TryGetValue(Manifest, out var manifest) || files.Count < 2 ||
            files.Count > 1024 || files.Values.Sum(b => b.LongLength) > MaxBytes)
            throw new InvalidDataException("缺少版本清单或配置总大小超过 64 MiB");
        using var doc = JsonDocument.Parse(manifest);
        var root = doc.RootElement;
        if (root.EnumerateObject().Count() != 2) throw new InvalidDataException("版本清单格式错误");
        var tables = root.GetProperty("Tables");
        foreach (var item in tables.EnumerateObject())
        {
            string name = CheckName(item.Name);
            if (name == Manifest || !files.TryGetValue(name, out var bytes) || !Hashes.TryAdd(name, Hash(bytes)) ||
                Hashes[name] != item.Value.GetString())
                throw new InvalidDataException($"配置缺失、重复或哈希不匹配 {name}");
            if (previous?.Hashes.GetValueOrDefault(name) == Hashes[name])
            {
                Files[name] = previous.Files[name];
                Counts.Add(name, previous.Counts[name]);
                Columns.Add(name, previous.Columns[name]);
                CommonColumns.Add(name, previous.CommonColumns[name]);
                continue;
            }
            using var table = JsonDocument.Parse(bytes);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> common = null;
            foreach (var row in table.RootElement.EnumerateObject())
            {
                if (!ids.Add(row.Name) || row.Value.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"{name} 行格式错误或 ID 重复 {row.Name}");
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var field in row.Value.EnumerateObject())
                    if (!keys.Add(field.Name)) throw new InvalidDataException($"{name} 字段重复 {field.Name}");
                columns.UnionWith(keys);
                if (common == null) common = keys;
                else common.IntersectWith(keys);
            }
            Columns.Add(name, columns);
            CommonColumns.Add(name, common ?? new(StringComparer.OrdinalIgnoreCase));
            Counts.Add(name, ids.Count);
        }
        var input = string.Concat(Hashes.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}:{x.Value}\n"));
        Version = Hash(Encoding.UTF8.GetBytes(input));
        if (files.Count != Hashes.Count + 1 || Version != root.GetProperty("Version").GetString())
            throw new InvalidDataException("文件集合或总版本与 ConfigVersion.json 不一致");
    }
}
