using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RimworldLogServer.Services;

public sealed class ModInfo
{
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Dir { get; set; } = "";
    public bool Active { get; set; }
    public List<string> Assemblies { get; set; } = new();
}

internal sealed class DllRecord
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public long Mtime { get; set; }
    public string Assembly { get; set; } = "";
    public List<string> Namespaces { get; set; } = new();
}

internal sealed class IndexCache
{
    public string Version { get; set; } = "";
    public List<DllRecord> Dlls { get; set; } = new();
    public List<ModInfo> Mods { get; set; } = new();
}

/// <summary>命名空间/程序集 → packageId 索引，用于把报错栈归因到具体模组。</summary>
public sealed class ModIndex
{
    private static readonly Dictionary<string, (ModIndex index, DateTime at)> _shared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new();
    private readonly Dictionary<string, string> _nsToPkg = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _asmToPkg = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModInfo> _byPkg = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _nameToPkg = new(StringComparer.OrdinalIgnoreCase);

    public List<ModInfo> Mods { get; } = new();
    public string Version { get; private set; } = "";
    public int DllCount { get; private set; }
    public int NamespaceCount => _nsToPkg.Count;
    public long BuildMs { get; private set; }
    public int ReusedDlls { get; private set; }
    public int ParsedDlls { get; private set; }

    public static readonly string[] VanillaPrefixes =
    {
        "Verse.", "RimWorld.", "UnityEngine", "Unity.", "System.", "Microsoft.", "Mono.", "HarmonyLib", "0Harmony"
    };

    public static string StateDir(string root) => Path.Combine(root, "_State", "logmcp");
    public static string CachePath(string root, string version) => Path.Combine(StateDir(root), $"modindex_{version}.json");

    public static ModIndex Build(string root, string version, bool force = false)
    {
        var key = Path.GetFullPath(root).TrimEnd('\\') + "|" + version;
        if (!force)
        {
            lock (_lock)
            {
                if (_shared.TryGetValue(key, out var hit) && (DateTime.UtcNow - hit.at).TotalSeconds < 180)
                    return hit.index;
            }
        }

        var sw = Stopwatch.StartNew();
        var index = new ModIndex { Version = version };
        var gameDir = Path.Combine(root, version);
        var modsDir = Path.Combine(gameDir, "Mods");
        var saveData = Path.Combine(root, version + "-SaveData");
        var cachePath = CachePath(root, version);

        var activeIds = ReadActiveMods(Path.Combine(saveData, "Config", "ModsConfig.xml"));

        var cached = new Dictionary<string, DllRecord>(StringComparer.OrdinalIgnoreCase);
        if (!force && File.Exists(cachePath))
        {
            try
            {
                var c = JsonSerializer.Deserialize<IndexCache>(File.ReadAllText(cachePath));
                if (c != null && c.Version == version)
                    foreach (var d in c.Dlls) cached[d.Path] = d;
            }
            catch { /* 缓存坏了就重建 */ }
        }

        var records = new List<DllRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(modsDir))
        {
            // 有些「整合包」把子模组放在 <mod>\Mods\<子模组> 下（如 P_xxx\Mods\CombatExtended），一并当独立模组扫描
            var modDirs = new List<(string dir, string? parentPkg, bool? parentActive)>();
            foreach (var d in Directory.EnumerateDirectories(modsDir))
            {
                var (ppkg, _) = ReadAbout(d);
                var pact = activeIds.Count == 0 || activeIds.Contains(ppkg);
                modDirs.Add((d, null, null));
                var nested = Path.Combine(d, "Mods");
                if (Directory.Exists(nested))
                    foreach (var nd in Directory.EnumerateDirectories(nested)) modDirs.Add((nd, ppkg, pact));
            }

            foreach (var (modDir, parentPkg, parentActive) in modDirs)
            {
                var (pkg, name) = ReadAbout(modDir);
                var info = new ModInfo
                {
                    PackageId = pkg,
                    Name = name,
                    Dir = modDir,
                    Active = parentActive ?? (activeIds.Count == 0 || activeIds.Contains(pkg))
                };
                if (string.IsNullOrEmpty(info.PackageId))
                    info.PackageId = parentPkg != null
                        ? parentPkg + ":" + NormalizeName(Path.GetFileName(modDir))
                        : "local:" + Path.GetFileName(modDir).ToLowerInvariant();
                index._nameToPkg[NormalizeName(info.Name)] = info.PackageId;
                index._nameToPkg[NormalizeName(Path.GetFileName(modDir))] = info.PackageId;

                foreach (var dll in EnumerateModDlls(modDir))
                {
                    var fi = new FileInfo(dll);
                    DllRecord rec;
                    if (cached.TryGetValue(dll, out var old) && old.Size == fi.Length && old.Mtime == fi.LastWriteTimeUtc.Ticks)
                    {
                        rec = old;
                        index.ReusedDlls++;
                    }
                    else
                    {
                        rec = ReadDll(dll);
                        rec.Size = fi.Length;
                        rec.Mtime = fi.LastWriteTimeUtc.Ticks;
                        index.ParsedDlls++;
                    }

                    // 同一模组常同时存在 1.5/1.6/1.7 多份同一个 DLL，按「包 + 程序集 + 命名空间集合」去重
                    var sig = info.PackageId + "|" + rec.Assembly + "|" + string.Join(",", rec.Namespaces);
                    if (seen.Add(sig)) records.Add(rec);

                    if (!string.IsNullOrEmpty(rec.Assembly) && !info.Assemblies.Contains(rec.Assembly))
                        info.Assemblies.Add(rec.Assembly);
                    foreach (var ns in rec.Namespaces)
                    {
                        if (!index._nsToPkg.ContainsKey(ns)) index._nsToPkg[ns] = pkg;
                        if (!string.IsNullOrEmpty(rec.Assembly) && !index._asmToPkg.ContainsKey(rec.Assembly))
                            index._asmToPkg[rec.Assembly] = pkg;
                    }
                }

                index.Mods.Add(info);
                if (!index._byPkg.ContainsKey(info.PackageId)) index._byPkg[info.PackageId] = info;
            }
        }

        index.DllCount = records.Count;
        try
        {
            Directory.CreateDirectory(StateDir(root));
            File.WriteAllText(cachePath, JsonSerializer.Serialize(new IndexCache { Version = version, Dlls = records, Mods = index.Mods }));
        }
        catch { /* 缓存写不进去不影响查询 */ }

        index.BuildMs = sw.ElapsedMilliseconds;
        lock (_lock) { _shared[key] = (index, DateTime.UtcNow); }
        return index;
    }

    internal static string NormalizeName(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    private static readonly Regex SkipDll = new(@"(\.resources\.dll$)|(^0Harmony\.dll$)", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Textures", "TexturesSmall", "TexturesLarge", "Sounds", "Audio", "Languages", "Defs", "Patches",
        "About", "Source", "obj", "bin", ".git", ".github", ".vs", "UI", "Interface", "Art", "Assets",
        "Meshes", "Shaders", "Fonts", "Prompts", "Screenshots", "Documentation", "Docs"
    };

    private static IEnumerable<string> EnumerateModDlls(string modDir)
    {
        var stack = new Stack<(string dir, int depth)>();
        stack.Push((modDir, 0));
        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var sub in subs)
            {
                var leaf = Path.GetFileName(sub);
                if (leaf.Equals("Assemblies", StringComparison.OrdinalIgnoreCase))
                {
                    string[] files;
                    try { files = Directory.GetFiles(sub, "*.dll"); } catch { continue; }
                    foreach (var f in files)
                    {
                        if (SkipDll.IsMatch(Path.GetFileName(f))) continue;
                        yield return f;
                    }
                    continue;
                }
                if (depth >= 5 || SkipDirs.Contains(leaf)) continue;
                stack.Push((sub, depth + 1));
            }
        }
    }

    private static DllRecord ReadDll(string path)
    {
        var rec = new DllRecord { Path = path };
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return rec;
            var md = pe.GetMetadataReader();
            if (md.IsAssembly)
                rec.Assembly = md.GetString(md.GetAssemblyDefinition().Name);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var handle in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(handle);
                var ns = md.GetString(td.Namespace);
                if (string.IsNullOrEmpty(ns)) continue;
                set.Add(ns);
                if (set.Count > 800) break;
            }
            rec.Namespaces = set.ToList();
        }
        catch { /* 坏 DLL 忽略 */ }
        return rec;
    }

    private static (string pkg, string name) ReadAbout(string modDir)
    {
        var candidates = new[] { Path.Combine(modDir, "About", "About.xml"), Path.Combine(modDir, "About.xml") };
        foreach (var c in candidates)
        {
            if (!File.Exists(c)) continue;
            try
            {
                var doc = XDocument.Load(c);
                var rootEl = doc.Root;
                if (rootEl == null) continue;
                var pkg = (string?)rootEl.Element("packageId") ?? (string?)rootEl.Element("modId") ?? "";
                var name = (string?)rootEl.Element("name") ?? Path.GetFileName(modDir);
                return (pkg.Trim(), name.Trim());
            }
            catch { }
        }
        return ("", Path.GetFileName(modDir));
    }

    private static HashSet<string> ReadActiveMods(string modsConfigPath)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(modsConfigPath)) return set;
        try
        {
            var doc = XDocument.Load(modsConfigPath);
            var active = doc.Root?.Element("activeMods");
            if (active == null) return set;
            foreach (var li in active.Elements("li"))
                if (!string.IsNullOrWhiteSpace(li.Value)) set.Add(li.Value.Trim());
        }
        catch { }
        return set;
    }

    public ModInfo? ByPackageId(string pkg) => _byPkg.TryGetValue(pkg, out var m) ? m : null;

    public sealed record Resolution(ModInfo? Mod, string Verdict, string Confidence, string Evidence);

    public Resolution Resolve(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return new Resolution(null, "unknown", "low", "");
        var s = symbol.Trim().Trim('"', '\'', '(', ')', ',');
        s = Regex.Replace(s, @"<.*?>", "");
        s = Regex.Replace(s, @"\[.*?\]|`\d+", "");
        s = s.Split(':')[0].Trim();

        foreach (var vp in VanillaPrefixes)
            if (s.StartsWith(vp, StringComparison.OrdinalIgnoreCase))
                return new Resolution(null, "vanilla", "high", $"类型/命名空间属于 {vp.TrimEnd('.')}");

        if (_asmToPkg.TryGetValue(s, out var byAsm))
        {
            var m = ByPackageId(byAsm);
            return new Resolution(m, "mod", "high", $"程序集名 {s} 精确匹配");
        }

        var parts = s.Split('.');
        for (int len = parts.Length; len >= 1; len--)
        {
            var ns = string.Join('.', parts.Take(len));
            if (_nsToPkg.TryGetValue(ns, out var pkg))
            {
                var m = ByPackageId(pkg);
                var conf = len == parts.Length ? "high" : len >= parts.Length - 1 ? "medium" : "low";
                return new Resolution(m, "mod", conf, $"命名空间前缀 {ns}");
            }
        }

        // DLL 索引没命中时（模组的类可能写在别的程序集里、或类型根本不存在），退回按模组名/文件夹名匹配
        foreach (var seg in new[] { s, parts[0] })
        {
            var norm = NormalizeName(seg);
            if (norm.Length < 4) continue;
            if (_nameToPkg.TryGetValue(norm, out var byName))
            {
                var m = ByPackageId(byName);
                return new Resolution(m, "mod", "medium", $"模组名/文件夹名匹配 {seg}");
            }
        }

        return new Resolution(null, "unknown", "low", "索引里没有匹配的命名空间、程序集或模组名");
    }
}





