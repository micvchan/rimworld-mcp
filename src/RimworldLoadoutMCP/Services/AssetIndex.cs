using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;

namespace RimworldLoadoutServer.Services;

public sealed class AssetIssue
{
    public string PackageId { get; set; } = "";
    public string Mod { get; set; } = "";
    public string DefType { get; set; } = "";
    public string DefName { get; set; } = "";
    public string TexPath { get; set; } = "";
    public string? ActualCase { get; set; }
    public List<string> Providers { get; set; } = new();
}

public sealed class AssetReport
{
    public int ModsScanned { get; set; }
    public int DefFiles { get; set; }
    public int References { get; set; }
    public int DistinctPaths { get; set; }
    public int TextureFiles { get; set; }
    public int Missing { get; set; }
    /// <summary>按模组统计缺失条数：几百个模组的环境里，先看谁在缺，比逐条翻 3000 条有用。</summary>
    public SortedDictionary<string, int> MissingByMod { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int CaseMismatch { get; set; }
    public int EmptyFiles { get; set; }
    public int DuplicatePaths { get; set; }
    public long DurationMs { get; set; }
    public List<AssetIssue> MissingList { get; } = new();
    public List<AssetIssue> EmptyList { get; } = new();
    public List<AssetIssue> CaseList { get; } = new();
    public List<(string path, List<string> providers)> Duplicates { get; } = new();
    public List<string> Errors { get; } = new();
}

/// <summary>
/// 贴图引用体检：只读 Defs XML 里的 texPath/texturePath，核对模组（含 Core 与 DLC）
/// 的 Textures 目录里有没有对应文件。不做渲染、不加载程序集。
/// </summary>
public static class AssetIndex
{
    private static readonly string[] Exts =
        { ".png", ".dds", ".jpg", ".jpeg", ".tga", ".psd", ".psb" };

    // Graphic_Multi 的 texPath 是前缀，实际文件带方位后缀；找不到本体时按这些后缀再找一遍。
    private static readonly string[] MultiSuffixes = { "_north", "_south", "_east", "_west" };

    private sealed record Provider(string PackageId, string Name, string Dir);

    private sealed class Hit
    {
        public string Path = "";
        public readonly List<string> Providers = new();
        public bool Empty;
    }

    private readonly record struct RawRef(string PackageId, string Mod, string DefType, string DefName, string TexPath);

    public static AssetReport Scan(string root, string version, LoadoutCatalog cat,
        string? filter, int top, bool includeWorkshop = true)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var report = new AssetReport();
        var errors = new ConcurrentBag<string>();

        Regex? rx = null;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            try { rx = new Regex(filter, RegexOptions.IgnoreCase); }
            catch (ArgumentException e) { errors.Add("filter 正则无效：" + e.Message); }
        }

        var providers = new List<Provider>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Core 与 DLC 在 <root>\<ver>\Data 下，也是 Def 与贴图的提供方；不带上它们会全员误报缺失。
        foreach (var dataDir in SafeDirs(Path.Combine(root, version, "Data")))
        {
            if (!Directory.Exists(Path.Combine(dataDir, "Defs")) &&
                !HasTextureDir(dataDir)) continue;
            var meta = LoadoutCatalog.ReadMeta(dataDir, version);
            var pkg = string.IsNullOrEmpty(meta.PackageId) ? "local:" + Path.GetFileName(dataDir) : meta.PackageId;
            if (rx != null && !rx.IsMatch(meta.Name) && !rx.IsMatch(pkg)) continue;
            if (!seenDirs.Add(Path.GetFullPath(dataDir))) continue;
            providers.Add(new Provider(pkg, meta.Name, dataDir));
        }

        var activeIds = new HashSet<string>(cat.ActiveIds, StringComparer.OrdinalIgnoreCase);
        foreach (var m in cat.Mods.Where(m => m.Active))
        {
            if (rx != null && !rx.IsMatch(m.Name) && !rx.IsMatch(m.PackageId) && !rx.IsMatch(m.Folder)) continue;
            if (!seenDirs.Add(Path.GetFullPath(m.Dir))) continue;
            providers.Add(new Provider(m.PackageId, m.Name, m.Dir));
        }

        WorkshopIndex? workshop = null;
        var providedIds = new HashSet<string>(providers.Select(p => p.PackageId), StringComparer.OrdinalIgnoreCase);
        if (includeWorkshop)
        {
            try
            {
                workshop = WorkshopIndex.Get(root);
                foreach (var w in workshop.Mods.Where(w => activeIds.Contains(w.PackageId)))
                {
                    if (rx != null && !rx.IsMatch(w.Name) && !rx.IsMatch(w.PackageId)) continue;
                    // 同一个 packageId 已经在 Mods 目录里（常见：Mods\P_xxxx 是工坊副本的复制品），
                    // 贴图索引按 packageId 记提供者，重复加一份只会让扫描时间翻倍。
                    if (providedIds.Contains(w.PackageId)) continue;
                    if (!seenDirs.Add(Path.GetFullPath(w.Dir))) continue;
                    providedIds.Add(w.PackageId);
                    providers.Add(new Provider(w.PackageId, w.Name, w.Dir));
                }
            }
            catch (Exception e) { errors.Add("工坊索引不可用：" + e.Message); }
        }

        report.ModsScanned = providers.Count;

        // ---- 1. 贴图索引：key = Textures 下的相对路径（去扩展名、小写），value 记录原始大小写与提供者
        var index = new Dictionary<string, Hit>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in providers)
        {
            foreach (var texDir in TextureDirs(p.Dir))
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(texDir, "*", SearchOption.AllDirectories); }
                catch (Exception e) { errors.Add($"{p.Name}: {e.Message}"); continue; }

                foreach (var f in files)
                {
                    var ext = Path.GetExtension(f);
                    if (!Exts.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                    string rel;
                    try { rel = Path.GetRelativePath(texDir, f).Replace('\\', '/'); }
                    catch { continue; }
                    var key = rel[..^ext.Length];
                    if (!index.TryGetValue(key, out var hit))
                    {
                        hit = new Hit { Path = key };
                        index[key] = hit;
                    }
                    if (!hit.Providers.Contains(p.PackageId, StringComparer.OrdinalIgnoreCase))
                        hit.Providers.Add(p.PackageId);
                    report.TextureFiles++;
                    try { if (new FileInfo(f).Length == 0) hit.Empty = true; } catch { }
                }
            }
        }

        // 原版与 DLC 的贴图不在 Data\Core\Textures 里，而是打进 <root>\<ver>\Assets.zip 的
        // Resources/Textures/…（还是 .psd.dds.split 分片）。不把它们算进来，模组引用原版贴图会全员误报缺失。
        var vanilla = AddVanillaAssets(root, version, index, errors);
        report.TextureFiles += vanilla;

        // ---- 2. 扫 Defs 里所有 texPath / texturePath
        var refs = new ConcurrentBag<RawRef>();
        var defFiles = 0;
        Parallel.ForEach(providers, p =>
        {
            foreach (var file in DefXmlFiles(p.Dir))
            {
                Interlocked.Increment(ref defFiles);
                try
                {
                    foreach (var r in ReadRefs(file, p))
                        refs.Add(r);
                }
                catch (Exception e) { errors.Add($"{p.Name}/{Path.GetFileName(file)}: {e.Message}"); }
            }
        });
        report.DefFiles = defFiles;

        // ---- 3. 逐个引用判定
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicatePaths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var seenIssue = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in refs)
        {
            if (!distinct.Add(r.TexPath)) continue;   // 同一路径只判一次，计数按去重后算
            Hit? hit = null;
            string? matchedKey = null;
            foreach (var key in Candidates(r.TexPath))
                if (index.TryGetValue(key, out hit)) { matchedKey = key; break; }

            if (hit == null)
            {
                report.Missing++;
                report.MissingByMod[r.PackageId] = report.MissingByMod.TryGetValue(r.PackageId, out var n) ? n + 1 : 1;
                if (report.MissingList.Count < top)
                    report.MissingList.Add(Issue(r, null));
                continue;
            }

            if (!string.Equals(hit.Path, matchedKey, StringComparison.Ordinal))
            {
                report.CaseMismatch++;
                if (report.CaseList.Count < top)
                {
                    var i = Issue(r, hit.Path);
                    i.ActualCase = hit.Path;
                    report.CaseList.Add(i);
                }
            }

            if (hit.Empty)
            {
                report.EmptyFiles++;
                if (report.EmptyList.Count < top)
                    report.EmptyList.Add(Issue(r, hit.Path));
            }

            // 多个模组提供同一张图会按加载顺序互相覆盖；原版资产被模组覆盖是常态，不算重复提供。
            var modProviders = hit.Providers.Where(p => !p.Equals("ludeon.assets", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (modProviders.Count > 1)
            {
                report.DuplicatePaths++;
                if (duplicatePaths.Count < top) duplicatePaths[r.TexPath] = modProviders;
            }
        }

        // 计数按「去重后的引用路径」算，避免同一张图被 50 个 Def 引用就把数字放大 50 倍。
        report.References = refs.Count;
        report.DistinctPaths = distinct.Count;

        foreach (var d in duplicatePaths)
            report.Duplicates.Add((d.Key, d.Value));

        report.DurationMs = sw.ElapsedMilliseconds;
        report.Errors.AddRange(errors.Distinct().Take(20));
        return report;

        AssetIssue Issue(RawRef r, string? resolved) => new()
        {
            PackageId = r.PackageId,
            Mod = r.Mod,
            DefType = r.DefType,
            DefName = r.DefName,
            TexPath = r.TexPath,
            ActualCase = resolved
        };
    }

    private static IEnumerable<string> Candidates(string texPath)
    {
        yield return texPath;
        // Graphic_Multi：实际文件是 <path>_north / _south / _east / _west
        foreach (var s in MultiSuffixes) yield return texPath + s;

        // Graphic_Random：texPath 当目录用，文件是 <path>/<末段>A … <path>/<末段>D
        var leaf = texPath[(texPath.LastIndexOf('/') + 1)..];
        if (leaf.Length > 0)
            foreach (var s in new[] { "A", "B", "C", "D" })
                yield return texPath + "/" + leaf + s;

        // 少数老模组把 A–D 直接接在路径后面
        foreach (var s in new[] { "A", "B", "C", "D" }) yield return texPath + s;
    }

    private static IEnumerable<RawRef> ReadRefs(string file, Provider p)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            CloseInput = true
        };

        using var reader = XmlReader.Create(file, settings);
        var defType = "";
        var defName = "";
        var insideDef = false;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var name = reader.LocalName;
                // <Defs> 是根元素（Depth 0），Def 在 Depth 1，defName 在 Depth 2。
                if (!insideDef && reader.Depth == 1 && name != "Defs")
                {
                    defType = name;
                    defName = "";
                    insideDef = true;
                }
                else if (insideDef && reader.Depth == 2 && name == "defName" && defName.Length == 0)
                {
                    defName = reader.ReadElementContentAsString().Trim();
                }
                else if (insideDef && (name == "texPath" || name == "texturePath"))
                {
                    var raw = reader.ReadElementContentAsString().Trim();
                    if (insideDef && IsPlausible(raw))
                        yield return new RawRef(p.PackageId, p.Name, defType, defName, Normalize(raw));
                }
            }
        }
    }

    private static bool IsPlausible(string s) =>
        s.Length is > 0 and < 300 &&
        !s.Contains('{') && !s.Contains('$') && !s.Contains("..") && !s.StartsWith("http");

    private static string Normalize(string s)
    {
        var v = s.Replace('\\', '/').Trim();
        while (v.StartsWith('/')) v = v[1..];
        foreach (var ext in Exts)
            if (v.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { v = v[..^ext.Length]; break; }
        return v;
    }

    /// <summary>
    /// 原版与 DLC 的贴图打包在 &lt;root&gt;\&lt;ver&gt;\Assets.zip 的 Resources/Textures/ 下（.psd.dds.split 分片），
    /// 不落成独立文件。缺了这一步，任何引用原版贴图的模组都会被误报成缺图。
    /// </summary>
    private static int AddVanillaAssets(string root, string version,
        Dictionary<string, Hit> index, ConcurrentBag<string> errors)
    {
        // Core 在 <root>\<ver>\Assets.zip；每个 DLC 各带一份 <root>\<ver>\Data\<DLC>\Assets.zip。
        var zips = new List<string> { Path.Combine(root, version, "Assets.zip") };
        var dataDir = Path.Combine(root, version, "Data");
        if (Directory.Exists(dataDir))
            zips.AddRange(SafeDirs(dataDir).Select(d => Path.Combine(d, "Assets.zip")));

        var added = 0;
        foreach (var zip in zips)
        {
            if (!File.Exists(zip)) continue;
            try
            {
                using var archive = ZipFile.OpenRead(zip);
                foreach (var e in archive.Entries)
                {
                    var n = e.FullName.Replace('\\', '/');
                    // Core 用 Resources/Textures/…，DLC 的包直接用 Textures/…
                    string? rel = n.StartsWith("Resources/Textures/", StringComparison.OrdinalIgnoreCase) ? n["Resources/Textures/".Length..]
                        : n.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase) ? n["Textures/".Length..]
                        : null;
                    if (rel == null) continue;
                    var key = StripPackedTexture(rel);
                    if (key.Length == 0) continue;

                    if (!index.TryGetValue(key, out var hit))
                    {
                        hit = new Hit { Path = key };
                        index[key] = hit;
                    }
                    if (!hit.Providers.Contains("ludeon.assets", StringComparer.OrdinalIgnoreCase))
                        hit.Providers.Add("ludeon.assets");
                    added++;
                }
            }
            catch (Exception e) { errors.Add($"Assets.zip 读取失败（{Path.GetFileName(Path.GetDirectoryName(zip))}）：{e.Message}"); }
        }
        return added;
    }

    private static string StripPackedTexture(string rel)
    {
        // 打包贴图可能是 Foo.png.dds.split / Foo.psd.dds.split，逐层剥到只剩路径。
        var v = rel;
        for (int guard = 0; guard < 4; guard++)
        {
            var ext = Path.GetExtension(v);
            if (ext.Length == 0) break;
            var isTexture = Exts.Contains(ext, StringComparer.OrdinalIgnoreCase)
                            || ext.Equals(".dds", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".split", StringComparison.OrdinalIgnoreCase);
            if (!isTexture) break;
            v = v[..^ext.Length];
        }
        return v;
    }

    private static bool HasTextureDir(string dir)
    {
        try { return Directory.EnumerateDirectories(dir, "Textures", SearchOption.AllDirectories).Any(); }
        catch { return false; }
    }

    /// <summary>任意深度的 Textures 目录（LoadFolders 会把它们放在 1.7/ 之类的子目录下），去掉被上层包含的重复项。</summary>
    private static List<string> TextureDirs(string modDir)
    {
        var result = new List<string>();
        try
        {
            var all = Directory.EnumerateDirectories(modDir, "Textures", SearchOption.AllDirectories)
                .OrderBy(d => d.Length).ToList();
            foreach (var d in all)
            {
                if (result.Any(r => d.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    continue;
                result.Add(d);
            }
        }
        catch { }
        return result;
    }

    private static IEnumerable<string> DefXmlFiles(string modDir)
    {
        IEnumerable<string> all;
        try { all = Directory.EnumerateFiles(modDir, "*.xml", SearchOption.AllDirectories); }
        catch { yield break; }

        var modFull = Path.GetFullPath(modDir).TrimEnd('\\') + "\\";
        foreach (var f in all)
        {
            string rel;
            try { rel = Path.GetRelativePath(modFull, f).Replace('\\', '/'); }
            catch { continue; }
            // 只看 Defs/ 下的定义文件；Patches/ 里的 PatchOperation 引用的是别人的贴图，算进来全是误报。
            if (!rel.Contains("/Defs/", StringComparison.OrdinalIgnoreCase) &&
                !rel.StartsWith("Defs/", StringComparison.OrdinalIgnoreCase)) continue;
            yield return f;
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).ToList() : new List<string>(); }
        catch { return new List<string>(); }
    }
}
