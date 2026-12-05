using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RimworldLoadoutServer.Services;

public sealed class ModMeta
{
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Dir { get; set; } = "";
    public bool Active { get; set; }
    public int OrderIndex { get; set; } = -1;
    public List<string> SupportedVersions { get; set; } = new();
    public bool SupportsTarget { get; set; }
    public List<string> Dependencies { get; set; } = new();
    public List<string> LoadAfter { get; set; } = new();
    public List<string> LoadBefore { get; set; } = new();
    public List<string> IncompatibleWith { get; set; } = new();
    public bool HasLoadFolders { get; set; }
    public List<string> LoadFolderSections { get; set; } = new();
    public bool HasTargetFolders { get; set; }
    public bool IsSteam { get; set; }
    public bool HasPackageId { get; set; }
    public int DuplicateCount { get; set; }
    /// <summary>副本来源：<c>mods_dir</c>（版本 Mods 目录）或 <c>workshop</c>（工坊 content 目录）。未标注时按 mods_dir 处理。</summary>
    public string? Source { get; set; }
    /// <summary>About.xml 里自报的工坊 ID。工坊模组的目录名就是 ID，两者不符说明这份是从别处转载/改包来的。</summary>
    public string? PublishedFileId { get; set; }
}

internal sealed class CatalogCache
{
    public int Schema { get; set; }
    public string Version { get; set; } = "";
    public string Signature { get; set; } = "";
    public List<ModMeta> Mods { get; set; } = new();
    public List<string> ActiveIds { get; set; } = new();
    public string ModsConfigVersion { get; set; } = "";
}

public sealed class LoadoutCatalog
{
    /// <summary>缓存结构版本：改了 ModMeta 的字段就 +1，让旧缓存自动失效而不是读出半份数据。</summary>
    // 3：版本化依赖只认 v<目标版本> 那一段（2 及更早会把所有版本并集套上去）
    internal const int CatalogCacheSchema = 3;

    private static readonly Dictionary<string, LoadoutCatalog> Shared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public List<ModMeta> Mods { get; } = new();
    public List<string> ActiveIds { get; } = new();
    public string Version { get; private set; } = "";
    public string Root { get; private set; } = "";
    public string ModsConfigPath { get; private set; } = "";
    public string ModsConfigVersion { get; private set; } = "";
    public long BuildMs { get; private set; }
    public bool FromCache { get; private set; }

    public static string StateDir(string root) => Path.Combine(root, "_State", "loadout");
    public static string CachePath(string root, string version) => Path.Combine(StateDir(root), $"catalog_{version}.json");

    public static string ModsConfigPathFor(string root, string version) =>
        Path.Combine(root, version + "-SaveData", "Config", "ModsConfig.xml");

    /// <summary>
    /// 游戏数据目录（Config / Saves 的父目录）。最近一次启动带 <c>-savedatafolder</c> 就是那个目录，
    /// 不带就是 LocalLow\...\RimWorld by Ludeon Studios。Saves 也按这条走，否则会一直读
    /// &lt;root&gt;\&lt;ver&gt;-SaveData 里那份过期镜像，报出一个你根本没在玩的存档。
    /// </summary>
    public static string GameDataDir(string root, string version)
    {
        var mirror = Path.Combine(root, version + "-SaveData");
        var cfg = LoadoutAnalyzer.ConfigPathOfLastLaunch(root, version);
        if (string.IsNullOrEmpty(cfg)) return mirror;
        var dir = Path.GetDirectoryName(Path.GetDirectoryName(cfg));
        return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : mirror;
    }

    /// <summary>
    /// 游戏真正会读的那份 ModsConfig。带 <c>-savedatafolder</c> 启动时在存档目录下，不带时在
    /// LocalLow\...\Config。只按约定猜 &lt;root&gt;\&lt;ver&gt;-SaveData 会在「不带参数启动过」的机器上
    /// 读到一份过期镜像：体检全绿、进游戏还是旧顺序。
    /// </summary>
    public static string ResolveModsConfigPath(string root, string version)
    {
        var mirror = ModsConfigPathFor(root, version);
        var last = LoadoutAnalyzer.ConfigPathOfLastLaunch(root, version);
        if (string.IsNullOrEmpty(last)) return mirror;
        if (File.Exists(last)) return last;
        return File.Exists(mirror) ? mirror : last;
    }

    public ModMeta? ByPackage(string pkg) =>
        Mods.FirstOrDefault(m => string.Equals(m.PackageId, pkg, StringComparison.OrdinalIgnoreCase));

    public static LoadoutCatalog Build(string root, string version, bool force = false)
    {
        var key = Path.GetFullPath(root).TrimEnd('\\') + "|" + version;
        if (!force)
        {
            lock (Gate)
                if (Shared.TryGetValue(key, out var hit)) return hit;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var catalog = new LoadoutCatalog { Version = version, Root = Path.GetFullPath(root) };
        catalog.ModsConfigPath = ResolveModsConfigPath(root, version);

        var activeIds = ReadActiveIds(catalog.ModsConfigPath, out var cfgVersion);
        catalog.ActiveIds.AddRange(activeIds);
        catalog.ModsConfigVersion = cfgVersion;

        var signature = BuildSignature(root, version, catalog.ModsConfigPath);
        var cachePath = CachePath(root, version);

        List<ModMeta>? cached = null;
        if (!force && File.Exists(cachePath))
        {
            try
            {
                var c = JsonSerializer.Deserialize<CatalogCache>(File.ReadAllText(cachePath));
                if (c != null && c.Schema == CatalogCacheSchema && c.Version == version && c.Signature == signature)
                {
                    cached = c.Mods;
                    catalog.FromCache = true;
                }
            }
            catch { }
        }

        if (cached != null)
        {
            catalog.Mods.AddRange(cached);
        }
        else
        {
            var modsDir = Path.Combine(root, version, "Mods");
            if (Directory.Exists(modsDir))
            {
                var dirs = EnumerateModDirs(modsDir);

                foreach (var dir in dirs)
                {
                    var hasAbout = File.Exists(Path.Combine(dir, "About", "About.xml")) ||
                                   File.Exists(Path.Combine(dir, "About.xml"));
                    if (!hasAbout) continue;   // 子目录/DLC 副本不是独立模组
                    var meta = ReadMeta(dir, version);
                    if (!meta.HasPackageId) continue;   // About 里没 packageId 的不是正式模组（DLC 副本等）
                    meta.OrderIndex = activeIds.FindIndex(x => string.Equals(x, meta.PackageId, StringComparison.OrdinalIgnoreCase));
                    meta.Active = meta.OrderIndex >= 0;
                    catalog.Mods.Add(meta);
                }
            }

            try
            {
                Directory.CreateDirectory(StateDir(root));
                File.WriteAllText(cachePath, JsonSerializer.Serialize(new CatalogCache
                {
                    Schema = CatalogCacheSchema,
                    Version = version,
                    Signature = signature,
                    Mods = catalog.Mods,
                    ActiveIds = activeIds,
                    ModsConfigVersion = cfgVersion
                }));
            }
            catch { }
        }

        // 重复 packageId 统计（同一模组同时存在两份时，游戏会随机取一个）
        foreach (var g in catalog.Mods.GroupBy(m => m.PackageId, StringComparer.OrdinalIgnoreCase))
        {
            var n = g.Count();
            if (n > 1) foreach (var m in g) m.DuplicateCount = n;
        }

        catalog.BuildMs = sw.ElapsedMilliseconds;
        lock (Gate) Shared[key] = catalog;
        return catalog;
    }

    private static string BuildSignature(string root, string version, string modsConfigPath)
    {
        var parts = new List<string>();
        if (File.Exists(modsConfigPath))
        {
            var fi = new FileInfo(modsConfigPath);
            parts.Add($"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}");
        }
        var modsDir = Path.Combine(root, version, "Mods");
        if (Directory.Exists(modsDir))
        {
            var dirs = EnumerateModDirs(modsDir);
            parts.Add(dirs.Count.ToString());
            var newest = dirs.Select(d =>
            {
                try { return new DirectoryInfo(d).LastWriteTimeUtc.Ticks; } catch { return 0L; }
            }).DefaultIfEmpty(0).Max();
            parts.Add(newest.ToString());

            // About.xml 的内容也算进签名：改 packageId 不会动目录时间戳，
            // 不上这一条的话，被换名的模组会一直躲在旧缓存后面。
            var abouts = new List<string>();
            foreach (var d in dirs)
            {
                foreach (var candidate in new[] { Path.Combine(d, "About", "About.xml"), Path.Combine(d, "About.xml") })
                {
                    try
                    {
                        var fi = new FileInfo(candidate);
                        if (fi.Exists) abouts.Add($"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}");
                    }
                    catch { }
                }
            }
            abouts.Sort(StringComparer.Ordinal);
            parts.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Join(";", abouts)))).Substring(0, 16));
        }
        return string.Join("|", parts);
    }

    /// <summary>Mods 目录本身 + 其下 Mods 子目录（合集包常见形态）。缓存签名与正式枚举共用同一套规则。</summary>
    internal static List<string> EnumerateModDirs(string modsDir)
    {
        var dirs = new List<string>();
        foreach (var d in Directory.EnumerateDirectories(modsDir))
        {
            dirs.Add(d);
            var nested = Path.Combine(d, "Mods");
            if (Directory.Exists(nested))
                foreach (var nd in Directory.EnumerateDirectories(nested)) dirs.Add(nd);
        }
        return dirs;
    }

    public static List<string> ReadActiveIds(string path, out string version)
    {
        version = "";
        var ids = new List<string>();
        if (!File.Exists(path)) return ids;
        try
        {
            var doc = XDocument.Load(path);
            var rootEl = doc.Root;
            version = (string?)rootEl?.Element("version") ?? "";
            var active = rootEl?.Element("activeMods");
            if (active != null)
                foreach (var li in active.Elements("li"))
                    if (!string.IsNullOrWhiteSpace(li.Value)) ids.Add(li.Value.Trim());
        }
        catch { }
        return ids;
    }

    private static readonly Regex AlphaNum = new("[^a-z0-9]+", RegexOptions.Compiled);

    internal static ModMeta ReadMeta(string dir, string version)
    {
        var meta = new ModMeta { Dir = dir, Folder = Path.GetFileName(dir) };
        var about = new[] { Path.Combine(dir, "About", "About.xml"), Path.Combine(dir, "About.xml") }
            .FirstOrDefault(File.Exists);
        if (about == null)
        {
            meta.PackageId = "local:" + AlphaNum.Replace(meta.Folder.ToLowerInvariant(), "");
            meta.Name = meta.Folder;
            return meta;
        }

        try
        {
            var doc = XDocument.Load(about);
            var r = doc.Root;
            if (r == null) return meta;

            meta.Name = ((string?)r.Element("name") ?? meta.Folder).Trim();
            meta.PackageId = ((string?)r.Element("packageId") ?? (string?)r.Element("modId") ?? "").Trim();
            meta.HasPackageId = !string.IsNullOrEmpty(meta.PackageId);

            // 只认 publishedFileId：steamAppId 是游戏本体 ID（294100），拿来比对会全员误报
            var pfid = (string?)r.Element("publishedFileId");
            if (!string.IsNullOrWhiteSpace(pfid) && pfid.Trim().All(char.IsDigit))
                meta.PublishedFileId = pfid.Trim();

            foreach (var v in r.Element("supportedVersions")?.Elements("li") ?? Enumerable.Empty<XElement>())
                meta.SupportedVersions.Add(v.Value.Trim());
            meta.SupportsTarget = meta.SupportedVersions.Count == 0 ||
                                  meta.SupportedVersions.Any(v => v == version);

            foreach (var d in r.Element("modDependencies")?.Elements("li") ?? Enumerable.Empty<XElement>())
            {
                var id = (string?)d.Element("packageId");
                if (!string.IsNullOrWhiteSpace(id)) meta.Dependencies.Add(id.Trim());
            }

            // 版本化声明只认当前版本那一段。以前找不到 v<目标版本> 时会把「所有版本并集」套上去，
            // 结果 Elite Bionics Framework（About.xml 里只有 v1.0–v1.5）在 1.7 上凭空多出一条
            // HugsLib 依赖：archo 的 problems 不报，模组自己也写着 HugsLib 是 optional。
            // 缺段就是没有——modDependenciesByVersion 存在的意义就是让各版本各说各话。
            static IEnumerable<XElement> VersionScoped(XElement metaRoot, string element, string ver) =>
                metaRoot.Element(element)?.Element("v" + ver)?.Elements("li") ?? Enumerable.Empty<XElement>();

            foreach (var li in VersionScoped(r, "modDependenciesByVersion", version))
            {
                var id = (string?)li.Element("packageId");
                if (!string.IsNullOrWhiteSpace(id) && !meta.Dependencies.Contains(id.Trim()))
                    meta.Dependencies.Add(id.Trim());
            }

            foreach (var x in r.Element("loadAfter")?.Elements("li") ?? Enumerable.Empty<XElement>())
                if (!string.IsNullOrWhiteSpace(x.Value)) meta.LoadAfter.Add(x.Value.Trim());
            foreach (var x in VersionScoped(r, "loadAfterByVersion", version))
                if (!string.IsNullOrWhiteSpace(x.Value) && !meta.LoadAfter.Contains(x.Value.Trim()))
                    meta.LoadAfter.Add(x.Value.Trim());
            foreach (var x in r.Element("forceLoadAfter")?.Elements("li") ?? Enumerable.Empty<XElement>())
                if (!string.IsNullOrWhiteSpace(x.Value) && !meta.LoadAfter.Contains(x.Value.Trim())) meta.LoadAfter.Add(x.Value.Trim());
            foreach (var x in r.Element("loadBefore")?.Elements("li") ?? Enumerable.Empty<XElement>())
                if (!string.IsNullOrWhiteSpace(x.Value)) meta.LoadBefore.Add(x.Value.Trim());
            foreach (var x in VersionScoped(r, "loadBeforeByVersion", version))
                if (!string.IsNullOrWhiteSpace(x.Value) && !meta.LoadBefore.Contains(x.Value.Trim()))
                    meta.LoadBefore.Add(x.Value.Trim());
            foreach (var x in r.Element("incompatibleWith")?.Elements("li") ?? Enumerable.Empty<XElement>())
                if (!string.IsNullOrWhiteSpace(x.Value)) meta.IncompatibleWith.Add(x.Value.Trim());
        }
        catch { }

        if (string.IsNullOrEmpty(meta.PackageId))
            meta.PackageId = "local:" + AlphaNum.Replace(meta.Folder.ToLowerInvariant(), "");

        var lf = Path.Combine(dir, "LoadFolders.xml");
        if (File.Exists(lf))
        {
            meta.HasLoadFolders = true;
            try
            {
                var doc = XDocument.Load(lf);
                var r = doc.Root;
                if (r != null)
                    foreach (var el in r.Elements())
                    {
                        meta.LoadFolderSections.Add(el.Name.LocalName);
                        if (string.Equals(el.Name.LocalName, "v" + version, StringComparison.OrdinalIgnoreCase))
                            meta.HasTargetFolders = true;
                    }
            }
            catch { }
        }

        meta.IsSteam = meta.Folder.All(char.IsDigit);
        return meta;
    }
}



