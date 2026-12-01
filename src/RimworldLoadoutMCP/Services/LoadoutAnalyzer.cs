using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace RimworldLoadoutServer.Services;

public sealed class Issue
{
    public string Severity { get; set; } = "warning"; // error / warning
    public string Code { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string Mod { get; set; } = "";
    public string Message { get; set; } = "";
    public int? Position { get; set; }
}

public sealed class SaveInfo
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string GameVersion { get; set; } = "";
    public List<string> ModIds { get; set; } = new();
    public int ModCount => ModIds.Count;
    public string ParseError { get; set; } = "";
}

public static class LoadoutAnalyzer
{
    private static readonly HashSet<string> CorePreceders = BuildCorePreceders();

    /// <summary>
    /// 必须排在最前面的核心模组。默认只放通用的几个（启动运行时、Harmony、加载进度条、游戏本体），
    /// 自己的模组如果也要求优先加载，用环境变量追加：RIMWORLD_CORE_FIRST="local.foo,bar.baz"。
    /// </summary>
    private static HashSet<string> BuildCorePreceders()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "qwq.bootstrapruntime", "brrainz.harmony", "ilyvion.loadingprogress", "ludeon.rimworld"
        };

        var extra = Environment.GetEnvironmentVariable("RIMWORLD_CORE_FIRST");
        if (!string.IsNullOrWhiteSpace(extra))
        {
            foreach (var id in extra.Split(new[] { ',', ';' },
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                set.Add(id);
        }
        return set;
    }

    public static List<Issue> CheckOrder(LoadoutCatalog cat)
    {
        var issues = new List<Issue>();
        var byPkg = new Dictionary<string, ModMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in cat.Mods)
            if (!byPkg.ContainsKey(m.PackageId)) byPkg[m.PackageId] = m;

        foreach (var m in cat.Mods.Where(x => x.DuplicateCount > 1).GroupBy(x => x.PackageId).Select(g => g.First()))
        {
            issues.Add(new Issue
            {
                Severity = "error",
                Code = "duplicate_package_id",
                PackageId = m.PackageId,
                Mod = m.Name,
                Message = $"packageId 出现 {m.DuplicateCount} 份（另一份在别的目录），游戏会随机取一个：{m.Folder}",
                Position = m.OrderIndex >= 0 ? m.OrderIndex + 1 : null
            });
        }

        foreach (var m in cat.Mods.Where(x => x.Active).OrderBy(x => x.OrderIndex))
        {
            if (!m.SupportsTarget)
                issues.Add(new Issue
                {
                    Severity = "warning",
                    Code = "version_mismatch",
                    PackageId = m.PackageId,
                    Mod = m.Name,
                    Message = $"About.xml 未声明支持 {cat.Version}（supportedVersions={string.Join(",", m.SupportedVersions)}）",
                    Position = m.OrderIndex + 1
                });

            foreach (var dep in m.Dependencies)
            {
                if (CorePreceders.Contains(dep) || dep.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase)) continue;
                if (!byPkg.TryGetValue(dep, out var d))
                {
                    issues.Add(new Issue
                    {
                        Severity = "error",
                        Code = "dependency_missing",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"依赖 {dep} 在 Mods 目录里根本不存在",
                        Position = m.OrderIndex + 1
                    });
                }
                else if (!d.Active)
                {
                    issues.Add(new Issue
                    {
                        Severity = "error",
                        Code = "dependency_inactive",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"依赖 {dep}（{d.Name}）没有启用",
                        Position = m.OrderIndex + 1
                    });
                }
                else if (d.OrderIndex > m.OrderIndex)
                {
                    issues.Add(new Issue
                    {
                        Severity = "error",
                        Code = "dependency_after_dependent",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"依赖 {dep}（{d.Name}）排在第 {d.OrderIndex + 1} 位，晚于本模组的第 {m.OrderIndex + 1} 位",
                        Position = m.OrderIndex + 1
                    });
                }
            }

            foreach (var after in m.LoadAfter)
            {
                if (!byPkg.TryGetValue(after, out var a) || !a.Active) continue;
                if (a.OrderIndex > m.OrderIndex)
                    issues.Add(new Issue
                    {
                        Severity = "warning",
                        Code = "load_after_violation",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"声明 loadAfter {after}（{a.Name}），但对方在第 {a.OrderIndex + 1} 位、本模组在第 {m.OrderIndex + 1} 位",
                        Position = m.OrderIndex + 1
                    });
            }

            foreach (var before in m.LoadBefore)
            {
                if (!byPkg.TryGetValue(before, out var b) || !b.Active) continue;
                if (b.OrderIndex < m.OrderIndex)
                    issues.Add(new Issue
                    {
                        Severity = "warning",
                        Code = "load_before_violation",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"声明 loadBefore {before}（{b.Name}），但对方在第 {b.OrderIndex + 1} 位、本模组在第 {m.OrderIndex + 1} 位",
                        Position = m.OrderIndex + 1
                    });
            }

            foreach (var inc in m.IncompatibleWith)
            {
                if (byPkg.TryGetValue(inc, out var i) && i.Active)
                    issues.Add(new Issue
                    {
                        Severity = "error",
                        Code = "incompatible_active",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"声明与 {inc}（{i.Name}）不兼容，但两者都已启用",
                        Position = m.OrderIndex + 1
                    });
            }
        }

        // 启用了但目录里找不到：多半是模组被删、或 packageId 被作者改过
        foreach (var id in cat.ActiveIds)
        {
            if (id.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase) || CorePreceders.Contains(id)) continue;
            if (byPkg.ContainsKey(id)) continue;
            issues.Add(new Issue
            {
                Severity = "error",
                Code = "active_not_found",
                PackageId = id,
                Mod = id,
                Message = "在 ModsConfig 里启用，但 Mods 目录里没有这个 packageId（被删或改名）",
                Position = cat.ActiveIds.IndexOf(id) + 1
            });
        }

        // Core / DLC 钉位：除前置加载器外，不应有模组排在 Core 之前
        var coreIdx = cat.ActiveIds.FindIndex(x => x.Equals("ludeon.rimworld", StringComparison.OrdinalIgnoreCase));
        if (coreIdx > 0)
        {
            for (int i = 0; i < coreIdx; i++)
            {
                var id = cat.ActiveIds[i];
                if (CorePreceders.Contains(id)) continue;
                var m = byPkg.TryGetValue(id, out var mm) ? mm : null;
                issues.Add(new Issue
                {
                    Severity = "warning",
                    Code = "before_core",
                    PackageId = id,
                    Mod = m?.Name ?? id,
                    Message = $"排在第 {i + 1} 位、位于 Core 之前；RimWorld 的 ParentName 继承对 Core 先后很敏感",
                    Position = i + 1
                });
            }
        }

        return issues
            .Where(i => !string.IsNullOrEmpty(i.Code))
            .OrderBy(i => i.Severity == "error" ? 0 : 1)
            .ThenBy(i => i.Position ?? int.MaxValue)
            .ToList();
    }

    // ---------------- 存档 ----------------

    public static SaveInfo ReadSave(string path)
    {
        var info = new SaveInfo { Path = path };
        if (!File.Exists(path)) { info.ParseError = "file_not_found"; return info; }
        try
        {
            var fi = new FileInfo(path);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Stream stream = fs;
            var magic = new byte[4];
            var read = fs.Read(magic, 0, 4);
            fs.Seek(0, SeekOrigin.Begin);
            if (read >= 2 && magic[0] == 0x1F && magic[1] == 0x8B)
                stream = new GZipStream(fs, CompressionMode.Decompress);
            else if (read >= 4 && magic[0] == 0x28 && magic[1] == 0xB5 && magic[2] == 0x2F && magic[3] == 0xFD)
                stream = new ZstdSharp.DecompressionStream(fs);   // RimWorld 1.6+ 存档用 zstd

            string text;
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var sb = new StringBuilder();
                var buf = new char[8192];
                int n;
                while ((n = reader.Read(buf, 0, buf.Length)) > 0)
                {
                    sb.Append(buf, 0, n);
                    if (sb.ToString().Contains("</meta>", StringComparison.Ordinal)) break;
                    if (sb.Length > 8_000_000) break;
                }
                text = sb.ToString();
            }

            var end = text.IndexOf("</meta>", StringComparison.Ordinal);
            var meta = end > 0 ? text[..end] : text;

            info.GameVersion = Match(meta, @"<gameVersion>(.*?)</gameVersion>");
            if (string.IsNullOrEmpty(info.GameVersion)) info.GameVersion = Match(meta, @"<version>(.*?)</version>");
            info.Name = Match(meta, @"<name>(.*?)</name>");
            foreach (Match m in Regex.Matches(meta, @"<modIds>(.*?)</modIds>", RegexOptions.Singleline))
                foreach (Match li in Regex.Matches(m.Groups[1].Value, @"<li>(.*?)</li>"))
                    info.ModIds.Add(li.Groups[1].Value.Trim());
        }
        catch (Exception ex)
        {
            info.ParseError = ex.Message;
        }
        return info;
    }

    private static string Match(string text, string pattern)
    {
        var m = Regex.Match(text, pattern, RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
}



