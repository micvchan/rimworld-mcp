using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace RimworldLoadoutServer.Services;

public sealed class Issue
{
    public string Severity { get; set; } = "warning"; // error / warning / info
    public string Code { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string Mod { get; set; } = "";
    public string Message { get; set; } = "";
    public int? Position { get; set; }
    /// <summary>被 loadorder-exceptions.json 里的已知例外命中：降成 info，不再进 errors/warnings 计数。</summary>
    public bool Waived { get; set; }
    public string Reason { get; set; } = "";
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

    /// <summary>把 packageId 压成纯小写字母数字，便于做"同源改名"的包含比较。</summary>
    private static string CompactId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var sb = new System.Text.StringBuilder(id.Length);
        foreach (var c in id.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>
    /// 判两个 packageId 是否很像"同一支模组换了个名字重新发布"：
    /// 压缩后其中一个是另一个的连续子串（如 Solaris.RatkinRaceMod → fxz.Solaris.RatkinRaceMod.odyssey）。
    /// 只作为降级提示用，不参与"已安装"判定。
    /// </summary>
    private static bool LooksLikeSameModRenamed(string oldId, string newId)
    {
        var a = CompactId(oldId);
        var b = CompactId(newId);
        if (a.Length < 10 || b.Length < 10 || a == b) return false;
        return b.Contains(a, StringComparison.Ordinal) || a.Contains(b, StringComparison.Ordinal);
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
                    var ws = WorkshopIndex.Get(cat.Root).ByPackage(dep);
                    if (ws != null)
                    {
                        // 依赖只在工坊目录里是常态（订阅的模组本来就不复制进 Mods）。
                        // 真正要看的是它有没有在 ModsConfig 里启用——工坊里躺着不等于会被加载。
                        var wsActive = cat.ActiveIds.Any(x => string.Equals(x, dep, StringComparison.OrdinalIgnoreCase));
                        issues.Add(wsActive
                            ? new Issue
                            {
                                Severity = "info",
                                Code = "dependency_in_workshop_only",
                                PackageId = m.PackageId,
                                Mod = m.Name,
                                Message = $"依赖 {dep}（{ws.Name}）由工坊副本提供，已在 ModsConfig 里启用",
                                Position = m.OrderIndex + 1
                            }
                            : new Issue
                            {
                                Severity = "error",
                                Code = "dependency_in_workshop_not_active",
                                PackageId = m.PackageId,
                                Mod = m.Name,
                                Message = $"依赖 {dep}（{ws.Name}）在工坊里，但 ModsConfig 没启用它，运行时会缺这个模组",
                                Position = m.OrderIndex + 1
                            });
                        continue;
                    }

                    // 同源改名：上游把 packageId 加了前缀/后缀重新发布（如 Solaris.RatkinRaceMod
                    // → fxz.Solaris.RatkinRaceMod.odyssey），依赖方还写着老 id。
                    var renamed = cat.Mods.FirstOrDefault(x => LooksLikeSameModRenamed(dep, x.PackageId))
                                  ?? WorkshopIndex.Get(cat.Root).Mods
                                      .Select(x => new { x.PackageId, x.Name })
                                      .Where(x => LooksLikeSameModRenamed(dep, x.PackageId))
                                      .Select(x => new ModMeta { PackageId = x.PackageId, Name = x.Name })
                                      .FirstOrDefault();
                    if (renamed != null)
                    {
                        issues.Add(new Issue
                        {
                            Severity = "warning",
                            Code = "dependency_id_changed",
                            PackageId = m.PackageId,
                            Mod = m.Name,
                            Message = $"依赖 {dep} 没找到，但本机有同源新 id「{renamed.PackageId}」（{renamed.Name}）；已按同源处理，注意对方的类型/Def 可能没完全对上",
                            Position = m.OrderIndex + 1
                        });
                        continue;
                    }

                    issues.Add(new Issue
                    {
                        Severity = "error",
                        Code = "dependency_missing",
                        PackageId = m.PackageId,
                        Mod = m.Name,
                        Message = $"依赖 {dep} 在 Mods 目录和工坊目录里都不存在",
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
                    // 同一个 About.xml 里既写「依赖 X」又写「loadBefore X」的模组是自相矛盾：
                    // 依赖要求 X 先、loadBefore 要求 X 后，两个都满足是不可能的。
                    var saysBefore = m.LoadBefore.Any(x => string.Equals(x, dep, StringComparison.OrdinalIgnoreCase));
                    var otherSaysAfter = d.LoadAfter.Any(x => string.Equals(x, m.PackageId, StringComparison.OrdinalIgnoreCase));

                    if (saysBefore && otherSaysAfter)
                    {
                        // 对方也声明 loadAfter 本模组 —— 两份文件互相印证「本模组在前」，
                        // 所以把那句依赖只当「必须启用」，不参与排序（否则这对模组永远排不出来）。
                        issues.Add(new Issue
                        {
                            Severity = "info",
                            Code = "dependency_order_ignored",
                            PackageId = m.PackageId,
                            Mod = m.Name,
                            Message = $"依赖 {dep}（{d.Name}）但双方都声明本模组在前（本 loadBefore、对方 loadAfter）；依赖只当「必须启用」，不参与排序",
                            Position = m.OrderIndex + 1
                        });
                    }
                    else
                    {
                        issues.Add(new Issue
                        {
                            Severity = "error",
                            Code = "dependency_after_dependent",
                            PackageId = m.PackageId,
                            Mod = m.Name,
                            Message = $"依赖 {dep}（{d.Name}）排在第 {d.OrderIndex + 1} 位，晚于本模组的第 {m.OrderIndex + 1} 位"
                                      + (saysBefore ? "；同一份 About.xml 又写了 loadBefore 对方，两句互斥，按依赖排" : ""),
                            Position = m.OrderIndex + 1
                        });
                    }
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
                {
                    // 自己写了 loadBefore 某个自己的依赖项：这句 loadBefore 必然做不到，
                    // 已经在上面的依赖判定里按依赖排了，这里不再重复报一条警告。
                    if (m.Dependencies.Any(x => string.Equals(x, before, StringComparison.OrdinalIgnoreCase)))
                    {
                        issues.Add(new Issue
                        {
                            Severity = "info",
                            Code = "declaration_conflict",
                            PackageId = m.PackageId,
                            Mod = m.Name,
                            Message = $"About.xml 自相矛盾：既依赖 {before}（{b.Name}）又声明 loadBefore 对方；实际按依赖排，loadBefore 这句当无效",
                            Position = m.OrderIndex + 1
                        });
                        continue;
                    }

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

        // 启用了但目录里找不到：多半是模组被删、或 packageId 被作者改过。
        // 但 RimWorld 会直接从工坊 content/294100 加载模组，没复制进 <root>\<ver>\Mods 的照样是「已安装」，
        // 只查 catalog（只扫 Mods 目录）会把几百个工坊模组误报成硬错误。
        var workshop = WorkshopIndex.Get(cat.Root);
        foreach (var id in cat.ActiveIds)
        {
            if (id.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase) || CorePreceders.Contains(id)) continue;
            if (byPkg.ContainsKey(id)) continue;

            var ws = workshop.ByPackage(id);
            if (ws != null)
            {
                issues.Add(new Issue
                {
                    // Steam 用户常态就是「订阅了、没复制进 Mods」，按条报 error/warning 会淹掉真问题
                    Severity = "info",
                    Code = "active_in_workshop_only",
                    PackageId = id,
                    Mod = ws.Name,
                    Message = $"在 ModsConfig 里启用，但 Mods 目录里没有它；工坊副本存在（{ws.Dir}），运行时会从工坊目录加载",
                    Position = cat.ActiveIds.IndexOf(id) + 1
                });
                continue;
            }

            issues.Add(new Issue
            {
                Severity = "error",
                Code = "active_not_found",
                PackageId = id,
                Mod = id,
                Message = workshop.Found
                    ? "在 ModsConfig 里启用，但 Mods 目录和工坊目录里都没有这个 packageId（被删或改名）"
                    : $"在 ModsConfig 里启用，Mods 目录里没有，且工坊目录未定位（{workshop.Error}）——无法确认是否已装",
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

        ApplyKnownExceptions(issues, cat.Root);
        AppendConfigCopyCheck(issues, cat.Root, cat.Version, cat.ModsConfigPath, cat.ActiveIds);

        return issues
            .Where(i => !string.IsNullOrEmpty(i.Code))
            .OrderBy(i => i.Severity == "error" ? 0 : i.Severity == "warning" ? 1 : 2)
            .ThenBy(i => i.Position ?? int.MaxValue)
            .ToList();
    }

    /// <summary>
    /// 最近一次启动真正会读的 ModsConfig。判断依据是日志里的
    /// “Save data folder overridden to X” —— GenFilePaths.ConfigFolderPath 就是 X\Config，
    /// 所以带 -savedatafolder 启动时配置在存档目录下，不带时才是 LocalLow\...\Config。
    /// </summary>
    public static string ConfigPathOfLastLaunch(string root, string version)
    {
        var up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var low = Path.Combine(up, "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios");
        var logs = new[]
        {
            Path.Combine(low, "Logs", "Player.log"),
            Path.Combine(root, version + "-SaveData", "Player.log")
        };
        foreach (var log in logs)
        {
            if (!File.Exists(log)) continue;
            try
            {
                var m = Regex.Matches(File.ReadAllText(log), @"Save data folder overridden to (.+)")
                    .Cast<Match>().LastOrDefault();
                if (m != null)
                    return Path.Combine(m.Groups[1].Value.Trim(), "Config", "ModsConfig.xml");
                // 日志在、但没这行 —— 这次启动没带 -savedatafolder，配置走默认位置。
                return Path.Combine(low, "Config", "ModsConfig.xml");
            }
            catch { }
        }
        return "";
    }

    private static List<string> ReadActiveIds(string path)
    {
        var list = new List<string>();
        try
        {
            var text = File.ReadAllText(path);
            var start = text.IndexOf("<activeMods>", StringComparison.OrdinalIgnoreCase);
            var end = start < 0 ? -1 : text.IndexOf("</activeMods>", start, StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end < 0) return list;
            foreach (Match m in Regex.Matches(text.Substring(start, end - start), @"<li>(.*?)</li>", RegexOptions.Singleline))
                list.Add(m.Groups[1].Value.Trim());
        }
        catch { }
        return list;
    }

    /// <summary>
    /// 对比「本工具检查的那份」和「最近一次启动会读的那份」。
    /// 正常安装里两者是同一个文件（都带 -savedatafolder）；只有不带参数启动过一次，
    /// 才会出现一份 LocalLow 的副本。两份都在、内容不同，才报配置分叉——
    /// 只报告，不改文件：同步动作交给调用方决定。
    /// </summary>
    private static void AppendConfigCopyCheck(List<Issue> issues, string root, string version, string primaryPath, List<string> activeIds)
    {
        var other = ConfigPathOfLastLaunch(root, version);
        if (string.IsNullOrEmpty(other) || !File.Exists(other)) return;
        if (string.Equals(Path.GetFullPath(other), Path.GetFullPath(primaryPath), StringComparison.OrdinalIgnoreCase)) return;

        var otherIds = ReadActiveIds(other);
        if (otherIds.Count == 0) return;

        var same = activeIds.Count == otherIds.Count;
        var firstDiff = -1;
        if (same)
        {
            for (int i = 0; i < activeIds.Count; i++)
                if (!string.Equals(activeIds[i], otherIds[i], StringComparison.OrdinalIgnoreCase)) { same = false; firstDiff = i; break; }
        }
        if (same) return;

        var detail = firstDiff >= 0
            ? $"，首个不同在第 {firstDiff + 1} 位（这里 {activeIds[firstDiff]} / 那边 {otherIds[firstDiff]}）"
            : $"，条目数 {activeIds.Count} / {otherIds.Count}";
        issues.Add(new Issue
        {
            Severity = "warning",
            Code = "config_copy_diverged",
            PackageId = "modsconfig",
            Mod = "ModsConfig.xml",
            Message = $"最近一次启动会读 {other}（{otherIds.Count} 条），和这里检查的那份不是同一个文件/内容{detail}；只改一边会得到「体检通过、进游戏还是旧顺序」"
        });
    }

    /// <summary>
    /// 已知例外：&lt;RIMWORLD_ROOT&gt;\_State\loadorder-exceptions.json。
    /// 有些排序违规是「故意的」（比如调试补丁必须抢在别人前面），或者改动成本比违规本身更大；
    /// 这类不要靠改顺序或改别人模组来消，记进这个文件、带上理由，体检时降成 info 并列在 waived 里。
    ///
    /// [ { "packageId": "keeptpa.nivarianrace", "code": "load_after_violation", "reason": "..." } ]
    /// code 留空表示这个 packageId 的所有问题都算例外（不建议，容易盖掉真问题）。
    /// </summary>
    private static void ApplyKnownExceptions(List<Issue> issues, string root)
    {
        var path = Path.Combine(root, "_State", "loadorder-exceptions.json");
        if (!File.Exists(path)) return;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var items = doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("exceptions", out var arr) ? arr : default;
            if (items.ValueKind != System.Text.Json.JsonValueKind.Array) return;

            foreach (var e in items.EnumerateArray())
            {
                var pkg = e.TryGetProperty("packageId", out var p) ? p.GetString() ?? "" : "";
                var code = e.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "";
                var reason = e.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
                if (pkg.Length == 0) continue;
                foreach (var i in issues)
                {
                    if (i.Waived) continue;
                    if (!string.Equals(i.PackageId, pkg, StringComparison.OrdinalIgnoreCase)) continue;
                    if (code.Length > 0 && !string.Equals(i.Code, code, StringComparison.OrdinalIgnoreCase)) continue;
                    i.Waived = true;
                    i.Severity = "info";
                    i.Reason = reason;
                    i.Message += string.IsNullOrEmpty(reason) ? "（已知例外）" : $"（已知例外：{reason}）";
                }
            }
        }
        catch
        {
            // 例外文件写坏了就当没有；不要因为一个可选文件让整次体检失败。
        }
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



