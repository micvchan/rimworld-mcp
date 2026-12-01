using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RimworldBuildServer.Services;

/// <summary>
/// 批量审计：把所有模组 DLL 的 API 检查结果按文件 hash 缓存，只重查变过的那些。
/// 用于「更新了一批模组，哪些会炸」这种整机扫的场景。
/// </summary>
public static class Audit
{
    public sealed class Entry
    {
        public string Hash { get; set; } = "";
        public long Size { get; set; }
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public Dictionary<string, int> ByCode { get; set; } = new();
        public List<string> Samples { get; set; } = new();
        public long CheckedAt { get; set; }
    }

    public sealed class ModResult
    {
        public string Dll { get; set; } = "";
        public string Mod { get; set; } = "";
        public string PackageId { get; set; } = "";
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public Dictionary<string, int> ByCode { get; set; } = new();
        public List<string> Samples { get; set; } = new();
        public bool FromCache { get; set; }
    }

    private static readonly string[] SkipNames =
    {
        "0Harmony", "System.", "Microsoft.", "Mono.", "netstandard"
    };

    public static string CachePath(string root, string version) =>
        Path.Combine(RefIndex.StateDir(root), $"audit_{version}.json");

    public static string CsvPath(string root, string version) =>
        Path.Combine(RefIndex.StateDir(root), $"audit_{version}.csv");

    private static Dictionary<string, Entry> LoadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            var json = File.ReadAllText(path);
            var doc = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json);
            return doc == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, Entry>(doc, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveCache(string path, Dictionary<string, Entry> cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(cache));
        }
        catch { }
    }

    public static string HashOf(string file)
    {
        using var sha = SHA256.Create();
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    public static string PackageIdOf(string dllPath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(dllPath)!);
        while (dir != null)
        {
            var about = Path.Combine(dir.FullName, "About", "About.xml");
            if (File.Exists(about))
            {
                try
                {
                    var text = File.ReadAllText(about);
                    var i = text.IndexOf("<packageId>", StringComparison.OrdinalIgnoreCase);
                    if (i >= 0)
                    {
                        var j = text.IndexOf("</packageId>", i, StringComparison.OrdinalIgnoreCase);
                        if (j > i)
                            return text[(i + 11)..j].Trim();
                    }
                }
                catch { }
                return "";
            }
            dir = dir.Parent;
        }
        return "";
    }

    /// <summary>
    /// 从路径里找出最近的一层版本目录（1.4 / 1.5 / 1.6 / 1.7 …），没有就返回 null。
    /// 模组常把多个版本的程序集放在 1.6\Assemblies、1.7\Assemblies 下，混着检查会制造大量假阳性。
    /// </summary>
    public static string? VersionTagOf(string path)
    {
        var dir = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(dir))
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 3 && name[0] == '1' && name[1] == '.' && char.IsDigit(name[2]))
                return name;
            var parent = Path.GetDirectoryName(dir);
            if (parent == null || parent == dir) break;
            dir = parent;
        }
        return null;
    }

    public static (List<string> Dlls, int Skipped) Dlls(string root, string version, string? extraDir, bool strictVersion)
    {
        var roots = new List<string> { Path.Combine(root, version, "Mods"), Path.Combine(root, "Mods") };
        var local = RimWorldPaths.LocalModsDir;
        if (local != null) roots.Add(local);
        if (!string.IsNullOrWhiteSpace(extraDir)) roots.Add(extraDir!);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        var skipped = 0;

        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(r)) continue;
            IEnumerable<string> files;
            try
            {
                // 1.7 起程序集可能是 .rimunity（PE 容器），不纳入会漏掉整个 1.7 原生模组群
                files = Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories)
                    .Where(f => f.Contains(@"\Assemblies\", StringComparison.OrdinalIgnoreCase)
                                && (f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                                    || f.EndsWith(".rimunity", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
            catch { continue; }

            foreach (var f in files)
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (SkipNames.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase))) continue;
                if (!seen.Add(f)) continue;
                if (strictVersion)
                {
                    var tag = VersionTagOf(f);
                    if (tag != null && !string.Equals(tag, version, StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }
                }
                list.Add(f);
            }
        }
        return (list.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), skipped);
    }

    public static (List<ModResult> Items, int FromCache, int Checked, long Ms, int Skipped) Run(
        string root, string version, string? extraDir, bool deepHarmony = true, bool strictVersion = true)
    {
        var (dlls, skipped) = Dlls(root, version, extraDir, strictVersion);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = RefIndex.Build(root, Path.Combine(root, version), version);
        var cachePath = CachePath(root, version);
        var cache = LoadCache(cachePath);

        var items = new List<ModResult>();
        int fromCache = 0, checkedCount = 0;
        var nextCache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        foreach (var dll in dlls)
        {
            var res = new ModResult { Dll = dll, PackageId = PackageIdOf(dll) };
            res.Mod = res.PackageId.Length > 0
                ? res.PackageId
                : new DirectoryInfo(Path.GetDirectoryName(dll)!).Parent?.Name ?? Path.GetFileNameWithoutExtension(dll);

            string hash;
            long size;
            try
            {
                var fi = new FileInfo(dll);
                size = fi.Length;
                hash = HashOf(dll);
            }
            catch { continue; }

            if (cache.TryGetValue(dll, out var hit) && hit.Hash == hash)
            {
                res.Errors = hit.Errors;
                res.Warnings = hit.Warnings;
                res.ByCode = hit.ByCode;
                res.Samples = hit.Samples;
                res.FromCache = true;
                fromCache++;
                nextCache[dll] = hit;
            }
            else
            {
                List<ApiIssue> issues;
                try
                {
                    issues = ApiChecker.Check(dll, idx, version);
                    if (deepHarmony)
                        issues.AddRange(ModChecks.CheckHarmonyTargets(dll, idx));
                }
                catch
                {
                    issues = new List<ApiIssue>();
                }

                var deduped = ModChecks.Dedup(issues);
                res.Errors = deduped.Count(i => i.Severity == "error");
                res.Warnings = deduped.Count(i => i.Severity != "error");
                res.ByCode = deduped.GroupBy(i => i.Code).ToDictionary(g => g.Key, g => g.Count());
                res.Samples = deduped.Take(3).Select(i => $"{i.Code}: {i.Message}").ToList();
                checkedCount++;

                nextCache[dll] = new Entry
                {
                    Hash = hash,
                    Size = size,
                    Errors = res.Errors,
                    Warnings = res.Warnings,
                    ByCode = res.ByCode,
                    Samples = res.Samples,
                    CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                };
            }

            items.Add(res);
        }

        SaveCache(cachePath, nextCache);
        sw.Stop();
        return (items, fromCache, checkedCount, sw.ElapsedMilliseconds, skipped);
    }

    public static string WriteCsv(string path, List<ModResult> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("errors,warnings,byCode,packageId,mod,dll");
        foreach (var i in items)
        {
            var byCode = string.Join(' ', i.ByCode.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}"));
            sb.Append(i.Errors).Append(',')
              .Append(i.Warnings).Append(',')
              .Append('"').Append(byCode.Replace("\"", "\"\"")).Append('"').Append(',')
              .Append('"').Append(i.PackageId.Replace("\"", "\"\"")).Append('"').Append(',')
              .Append('"').Append(i.Mod.Replace("\"", "\"\"")).Append('"').Append(',')
              .Append('"').Append(i.Dll.Replace("\"", "\"\"")).Append('"')
              .AppendLine();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }
}


