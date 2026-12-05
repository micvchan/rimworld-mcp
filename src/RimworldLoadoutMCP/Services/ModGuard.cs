using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 供应链体检：packageId 顶替（shadow）检测 + 内容指纹台账。
///
/// 威胁模型来自实际发生的事：工坊模组被改名重新上传，About.xml 里写别人的 packageId，
/// 玩家订阅但不启用也会在 Mods 目录留下副本——游戏只按 packageId 找模组，
/// 枚举顺序上先撞到哪个就加载哪个，于是「你启用的那个」可能根本没被读到。
///
/// 所以这里做两件事：
/// 1. 把「同一个 packageId 有几份副本、分别在哪、工坊 ID 对不对得上」摊开给人看；
/// 2. 记住某次验证过的内容长什么样（DLL 集合的哈希），下次有变化就指出来。
///
/// 只读元数据与文件哈希，不加载任何模组程序集。
/// </summary>
public static class ModGuard
{
    // ---------------- shadow ----------------

    public sealed record ShadowCopy(
        string Folder,
        string Dir,
        string? RealPath,
        bool IdEnabled,
        int EnumerationIndex,
        bool Steam,
        string? PublishedFileId,
        bool PublishedMatchesFolder,
        string Name,
        string Source);

    public sealed record ShadowGroup(
        string PackageId,
        string Risk,
        string Why,
        List<ShadowCopy> Copies);

    public sealed record SuspiciousId(string PackageId, string Folder, string Reason);

    public sealed class ShadowReport
    {
        public int Active { get; set; }
        public int Total { get; set; }
        public int High { get; set; }
        public int Medium { get; set; }
        public List<ShadowGroup> Groups { get; set; } = new();
        public List<SuspiciousId> Suspicious { get; set; } = new();
    }

    private static readonly HashSet<char> IdChars = new("abcdefghijklmnopqrstuvwxyz0123456789._-".ToCharArray());

    private static string Normalize(string id) => (id ?? "").Trim().ToLowerInvariant();

    public static ShadowReport BuildShadow(LoadoutCatalog cat, IReadOnlyList<ModMeta>? allCopies = null)
    {
        var outer = (allCopies ?? cat.Mods).ToList();
        var report = new ShadowReport
        {
            Total = outer.Count,
            Active = cat.ActiveIds.Count
        };

        var indexed = outer.Select((m, i) => (Meta: m, Index: i)).ToList();

        foreach (var g in indexed.GroupBy(x => Normalize(x.Meta.PackageId)))
        {
            // 同一份目录可能被两条路径枚举到（Mods\1103809207 是到工坊目录的 junction/软链）。
            // 那是一个物理副本，不是两份，按真实路径去重后再判断有没有撞车。
            var copies = g.OrderBy(x => x.Index)
                .GroupBy(x => RealKey(x.Meta.Dir))
                .Select(grp => grp.First())
                .OrderBy(x => x.Index)
                .ToList();
            if (copies.Count < 2) continue;

            var activeId = copies.Any(c => c.Meta.Active);
            var anySteam = copies.Any(c => c.Meta.IsSteam);
            var anyLocal = copies.Any(c => !c.Meta.IsSteam);
            var badPublished = copies.Any(c => c.Meta.IsSteam && c.Meta.PublishedFileId != null &&
                                               !string.Equals(c.Meta.PublishedFileId, c.Meta.Folder, StringComparison.OrdinalIgnoreCase));

            // RimPort.ps1 造出来的移植层：目录里带 About\_PortInfo.txt，声称支持 1.7 并把 1.7 映射到 v1.6 内容。
            // 这类撞车是「故意的」——同名两份里就是它要生效，工坊原件会被 ModLister 标成 *_steam 后不加载。
            var ported = copies.Where(c => File.Exists(Path.Combine(c.Meta.Dir, "About", "_PortInfo.txt"))).ToList();

            if (ported.Count > 0)
            {
                report.Groups.Add(new ShadowGroup(
                    copies[0].Meta.PackageId,
                    "info",
                    $"RimPort 移植层：{string.Join("、", ported.Select(c => c.Meta.Folder))} 带 About\\_PortInfo.txt，"
                    + "把 1.7 映射到模组自带的 v1.6 内容；游戏按 packageId 只会加载它，工坊原件被标 *_steam 后休眠——这是预期状态，别删",
                    copies.Select(c => new ShadowCopy(
                        c.Meta.Folder, c.Meta.Dir, TryLinkTarget(c.Meta.Dir), c.Meta.Active, c.Index,
                        c.Meta.IsSteam, c.Meta.PublishedFileId,
                        !c.Meta.IsSteam || c.Meta.PublishedFileId == null ||
                        string.Equals(c.Meta.PublishedFileId, c.Meta.Folder, StringComparison.OrdinalIgnoreCase),
                        c.Meta.Name, c.Meta.Source ?? "mods_dir")).ToList()));
                continue;
            }

            var why = new List<string> { $"{copies.Count} 份副本共用 packageId「{copies[0].Meta.PackageId}」" };
            if (activeId) why.Add("这个 id 在 ModsConfig 里是启用状态，因此游戏会加载枚举到的第一份，不一定是你要的那份");
            else why.Add("这些副本当前都没启用，但清单里一旦勾上就会变成上面的情况");
            if (anySteam && anyLocal) why.Add("工坊副本与本地副本并存（本地复制一份旧的没删是常见起因）");
            if (badPublished) why.Add("有工坊副本的 publishedFileId 与它所在的工坊目录号对不上，像是转载/改包");

            var risk = badPublished ? "high" : activeId ? "high" : "medium";
            if (risk == "high") report.High++; else report.Medium++;

            report.Groups.Add(new ShadowGroup(
                copies[0].Meta.PackageId,
                risk,
                string.Join("；", why),
                copies.Select(c => new ShadowCopy(
                    c.Meta.Folder,
                    c.Meta.Dir,
                    TryLinkTarget(c.Meta.Dir),
                    c.Meta.Active,
                    c.Index,
                    c.Meta.IsSteam,
                    c.Meta.PublishedFileId,
                    !c.Meta.IsSteam || c.Meta.PublishedFileId == null ||
                    string.Equals(c.Meta.PublishedFileId, c.Meta.Folder, StringComparison.OrdinalIgnoreCase),
                    c.Meta.Name,
                    c.Meta.Source ?? "mods_dir")).ToList()));
        }

        report.Groups = report.Groups
            .OrderByDescending(x => x.Risk == "high")
            .ThenBy(x => x.PackageId)
            .ToList();

        // packageId 本身的形状：正常是 [a-z0-9._-]，且必须有句点。奇怪写法常见于伪装（相似字符、超长、空段）
        foreach (var m in cat.Mods)
        {
            var raw = m.PackageId ?? "";
            var norm = Normalize(raw);
            var reason = "";
            if (norm.Length == 0) reason = "packageId 为空";
            else if (!norm.Contains('.')) reason = "packageId 里没有句点，不符合 Author.Mod 约定";
            else if (raw.Any(ch => !IdChars.Contains(char.ToLowerInvariant(ch)))) reason = "packageId 含非 [a-z0-9._-] 字符，可能借相似字形伪装";
            else if (norm.Length > 64) reason = "packageId 过长（>64），可能是为了在界面上截断显示";
            if (reason.Length > 0) report.Suspicious.Add(new SuspiciousId(raw, m.Folder, reason));
        }

        return report;
    }

    private static string? TryLinkTarget(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            return string.IsNullOrEmpty(di.LinkTarget) ? null : di.LinkTarget;
        }
        catch { return null; }
    }

    /// <summary>物理路径键：junction / 软链解析到目标目录，用来判断两条路径是不是同一份副本。</summary>
    public static string RealKey(string dir)
    {
        var path = dir;
        var link = TryLinkTarget(dir);
        if (!string.IsNullOrEmpty(link))
        {
            try
            {
                path = Path.IsPathRooted(link)
                    ? link
                    : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\')) ?? "", link));
            }
            catch { path = link!; }
        }
        try { return Path.GetFullPath(path).TrimEnd('\\').ToLowerInvariant(); }
        catch { return (path ?? "").TrimEnd('\\').ToLowerInvariant(); }
    }

    // ---------------- fingerprint ----------------

    public sealed class FpEntry
    {
        public string PackageId { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Dir { get; set; } = "";
        public bool Steam { get; set; }
        public string? PublishedFileId { get; set; }
        public int DllCount { get; set; }
        public long DllBytes { get; set; }
        public long MaxMtimeTicks { get; set; }
        public string DllHash { get; set; } = "";
        /// <summary>非 DLL 资源：XML、贴图、音频、配置等。投毒也可能落在这些文件上，所以一并记指纹。</summary>
        public int ResCount { get; set; }
        public long ResBytes { get; set; }
        public long ResMtimeTicks { get; set; }
        public string ResHash { get; set; } = "";
    }

    public sealed class FpLedger
    {
        public int Schema { get; set; } = 2;
        public string Version { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public int Root { get; set; }
        public List<FpEntry> Entries { get; set; } = new();
    }

    public static string LedgerPath(string root, string version) =>
        Path.Combine(LoadoutCatalog.StateDir(root), $"fingerprints_{version}.json");

    public static FpLedger? LoadLedger(string root, string version)
    {
        var p = LedgerPath(root, version);
        if (!File.Exists(p)) return null;
        try
        {
            var l = JsonSerializer.Deserialize<FpLedger>(File.ReadAllText(p));
            return l?.Schema == 2 ? l : null;
        }
        catch { return null; }
    }

    public static void SaveLedger(string root, string version, FpLedger ledger)
    {
        Directory.CreateDirectory(LoadoutCatalog.StateDir(root));
        var p = LedgerPath(root, version);
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(ledger, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, p, overwrite: true);
    }

    /// <summary>给「已启用的那些 id」下所有副本记指纹。未启用的不记——它们不是加载路径上的东西。</summary>
    public static FpLedger Capture(LoadoutCatalog cat, bool includeHashes = true)
    {
        var active = new HashSet<string>(cat.ActiveIds.Select(Normalize), StringComparer.Ordinal);
        var ledger = new FpLedger
        {
            Version = cat.Version,
            CreatedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ssK"),
            Root = 1
        };

        foreach (var m in cat.Mods)
        {
            if (!active.Contains(Normalize(m.PackageId))) continue;
            ledger.Entries.Add(Measure(m, includeHashes));
        }

        return ledger;
    }

    public static FpEntry Measure(ModMeta m, bool withHash)
    {
        var entry = new FpEntry
        {
            PackageId = m.PackageId,
            Folder = m.Folder,
            Dir = m.Dir,
            Steam = m.IsSteam,
            PublishedFileId = m.PublishedFileId
        };

        var dllParts = new List<string>();
        var resParts = new List<string>();
        long dllBytes = 0, resBytes = 0;
        long dllMaxTicks = 0, resMaxTicks = 0;
        int dllCount = 0, resCount = 0;

        try
        {
            foreach (var f in Directory.EnumerateFiles(m.Dir, "*", SearchOption.AllDirectories))
            {
                FileInfo fi;
                try { fi = new FileInfo(f); } catch { continue; }
                var rel = Path.GetRelativePath(m.Dir, f).Replace('\\', '/');
                var ext = Path.GetExtension(f).ToLowerInvariant();
                var isCode = ext == ".dll" || ext == ".rimunity";

                if (isCode)
                {
                    dllCount++;
                    dllBytes += fi.Length;
                    if (fi.LastWriteTimeUtc.Ticks > dllMaxTicks) dllMaxTicks = fi.LastWriteTimeUtc.Ticks;
                    if (withHash) dllParts.Add($"{rel}|{fi.Length}|{Sha256(f)}");
                }
                else
                {
                    resCount++;
                    resBytes += fi.Length;
                    if (fi.LastWriteTimeUtc.Ticks > resMaxTicks) resMaxTicks = fi.LastWriteTimeUtc.Ticks;
                    if (withHash) resParts.Add($"{rel}|{fi.Length}|{Sha256(f)}");
                }
            }
        }
        catch { }

        entry.DllCount = dllCount;
        entry.DllBytes = dllBytes;
        entry.MaxMtimeTicks = dllMaxTicks;
        entry.ResCount = resCount;
        entry.ResBytes = resBytes;
        entry.ResMtimeTicks = resMaxTicks;

        if (withHash)
        {
            dllParts.Sort(StringComparer.Ordinal);
            resParts.Sort(StringComparer.Ordinal);
            entry.DllHash = dllParts.Count == 0
                ? "none"
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", dllParts)))).ToLowerInvariant();
            entry.ResHash = resParts.Count == 0
                ? "none"
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", resParts)))).ToLowerInvariant();
        }

        return entry;
    }

    private static string Sha256(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch
        {
            return "unreadable";
        }
    }

    public sealed record FpChange(string Kind, string PackageId, string Folder, string Dir, string Detail);

    public sealed class FpDiff
    {
        public int Compared { get; set; }
        public int Hashed { get; set; }
        public List<FpChange> Changes { get; set; } = new();
        public List<string> NewlyEnabled { get; set; } = new();
        public List<string> Gone { get; set; } = new();

        public int Count(string kind) => Changes.Count(c => c.Kind == kind);
    }

    /// <summary>
    /// 和台账比。先比便宜的（DLL 数量 / 总字节 / 最新修改时间），只有便宜的变了才去算哈希——
    /// 这样常态下是一次文件枚举，不会每次都啃几百 MB。
    /// </summary>
    public static FpDiff Compare(LoadoutCatalog cat, FpLedger ledger)
    {
        var diff = new FpDiff { Compared = ledger.Entries.Count };
        var current = cat.Mods.ToList();

        var byIdDir = new Dictionary<string, List<ModMeta>>(StringComparer.Ordinal);
        foreach (var m in current)
        {
            var key = Normalize(m.PackageId) + "|" + NormalizeDir(m.Dir);
            if (!byIdDir.TryGetValue(key, out var list)) byIdDir[key] = list = new();
            list.Add(m);
        }

        var ledgerKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var e in ledger.Entries)
        {
            var key = Normalize(e.PackageId) + "|" + NormalizeDir(e.Dir);
            ledgerKeys.Add(key);

            if (!byIdDir.TryGetValue(key, out var hits) || hits.Count == 0)
            {
                // 目录还在但 packageId 变了；或者整个目录没了
                var sameDir = current.FirstOrDefault(m => NormalizeDir(m.Dir) == NormalizeDir(e.Dir));
                if (sameDir != null)
                    diff.Changes.Add(new FpChange("repackaged", e.PackageId, sameDir.Folder, e.Dir,
                        $"同一目录现在的 packageId 是「{sameDir.PackageId}」，与台账记录的「{e.PackageId}」不符"));
                else
                    diff.Gone.Add(e.PackageId);
                continue;
            }

            var m2 = hits[0];
            var nowCheap = Measure(m2, withHash: false);
            var dllCheap = nowCheap.DllCount != e.DllCount || nowCheap.DllBytes != e.DllBytes ||
                           nowCheap.MaxMtimeTicks != e.MaxMtimeTicks;
            var resCheap = nowCheap.ResCount != e.ResCount || nowCheap.ResBytes != e.ResBytes ||
                           nowCheap.ResMtimeTicks != e.ResMtimeTicks;

            if (!dllCheap && !resCheap) continue;

            // 便宜的变了：可能是「只是改了时间戳/重新下载」，也可能真变了，算哈希定案
            var hashed = Measure(m2, withHash: true);
            diff.Hashed++;
            var dllChanged = !string.Equals(hashed.DllHash, e.DllHash, StringComparison.Ordinal);
            var resChanged = !string.Equals(hashed.ResHash, e.ResHash, StringComparison.Ordinal);
            if (!dllChanged && !resChanged) continue;

            var what = new List<string>();
            if (dllChanged) what.Add("DLL/程序集");
            if (resChanged) what.Add("资源文件（XML/贴图/音频/配置）");
            var detail = $"模组内容与台账不同（{string.Join("、", what)}）。" +
                         $"寄存器：程序集 {e.DllCount} 个 / {e.DllBytes:N0} B → {hashed.DllCount} 个 / {hashed.DllBytes:N0} B，" +
                         $"资源 {e.ResCount} 个 / {e.ResBytes:N0} B → {hashed.ResCount} 个 / {hashed.ResBytes:N0} B。" +
                         "若是模组自己更新，属于正常；若不是你主动更新的，先别启动游戏，用 scan_mod 看一遍";
            diff.Changes.Add(new FpChange("changed", e.PackageId, m2.Folder, m2.Dir, detail));
        }

        // 同一个 id 冒出了台账里没有的副本 —— 这正是「顶替」的形状
        var ledgerIds = new HashSet<string>(ledger.Entries.Select(x => Normalize(x.PackageId)), StringComparer.Ordinal);
        foreach (var m in current)
        {
            var id = Normalize(m.PackageId);
            if (!ledgerIds.Contains(id)) continue;
            var key = id + "|" + NormalizeDir(m.Dir);
            if (ledgerKeys.Contains(key)) continue;
            diff.Changes.Add(new FpChange("shadow", m.PackageId, m.Folder, m.Dir,
                "这个 packageId 在台账里已有别的副本，现在又多了一份。谁被加载取决于枚举顺序——先当风险处理"));
        }

        // 只在「本机确实装着这个模组」的范围里报新增启用项。
        // DLC（Ludeon.RimWorld*）这类没有 Mods 目录的东西不该被算成「新启用」。
        var installedIds = new HashSet<string>(current.Select(m => Normalize(m.PackageId)), StringComparer.Ordinal);
        foreach (var id in cat.ActiveIds.Select(Normalize))
            if (installedIds.Contains(id) && !ledgerIds.Contains(id)) diff.NewlyEnabled.Add(id);

        return diff;
    }

    private static string NormalizeDir(string dir)
    {
        try { return Path.GetFullPath(dir).TrimEnd('\\').ToLowerInvariant(); }
        catch { return (dir ?? "").TrimEnd('\\').ToLowerInvariant(); }
    }
}
