using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace RimworldBuildServer.Services;

/// <summary>全模组 DLL 的类型名索引（只收类型名），用来判断 XML 里 Class= 指向的模组自定义类型到底还在不在。</summary>
public sealed class ModTypeIndex
{
    private readonly HashSet<string> _types = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, ModTypeIndex> Shared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public int DllCount { get; private set; }
    public int TypeCount => _types.Count;
    public long BuildMs { get; private set; }
    public bool FromCache { get; private set; }

    public bool Has(string full) => _types.Contains(full);

    /// <summary>该命名空间下是否已有别的类型（用来判断“命名空间还在、这个类型没了”）。</summary>
    public bool HasAnyNamespace(string ns) =>
        _types.Any(t => t.StartsWith(ns + ".", StringComparison.Ordinal) || t == ns);

    /// <summary>XML 里常用短名（如 PatchOperationAdd），按后缀兜底匹配。</summary>
    public bool HasSuffix(string suffix) =>
        _types.Any(t => t.EndsWith(suffix, StringComparison.Ordinal));

    private static string CachePath(string root, string version) =>
        Path.Combine(RefIndex.StateDir(root), $"modtypes_{version}.json.gz");

    public static ModTypeIndex Build(string root, string version, bool force = false)
    {
        lock (Gate)
            if (!force && Shared.TryGetValue(version, out var hit)) return hit;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = new ModTypeIndex();
        var cache = CachePath(root, version);

        if (!force && File.Exists(cache))
        {
            try
            {
                using var fs = File.OpenRead(cache);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                var list = JsonSerializer.Deserialize<List<string>>(gz);
                if (list != null)
                {
                    foreach (var t in list) idx._types.Add(t);
                    idx.FromCache = true;
                    idx.BuildMs = sw.ElapsedMilliseconds;
                    lock (Gate) Shared[version] = idx;
                    return idx;
                }
            }
            catch { }
        }

        var roots = new List<string>
        {
            Path.Combine(root, version, "Mods")
        };
        var localMods = RimWorldPaths.LocalModsDir;
        if (localMods != null) roots.Add(localMods);

        foreach (var r in roots.Where(Directory.Exists))
        {
            IEnumerable<string> dlls;
            try
            {
                // 1.7(Waylith) 起，模组程序集改用 .rimunity 容器（本质仍是 PE），
                // 只扫 *.dll 会把整个 1.7 原生模组群当透明，必须一并收进来。
                dlls = Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories)
                    .Where(f => f.Contains(@"\Assemblies\", StringComparison.OrdinalIgnoreCase)
                                && (f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                                    || f.EndsWith(".rimunity", StringComparison.OrdinalIgnoreCase)))
                    .Take(6000).ToList();
            }
            catch { continue; }

            foreach (var dll in dlls)
            {
                var name = Path.GetFileNameWithoutExtension(dll);
                if (name.Equals("0Harmony", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("System.", StringComparison.Ordinal) ||
                    name.StartsWith("Microsoft.", StringComparison.Ordinal) ||
                    name.StartsWith("Unity", StringComparison.Ordinal)) continue;
                idx.DllCount++;
                ReadTypes(dll, idx);
            }
        }

        try
        {
            Directory.CreateDirectory(RefIndex.StateDir(root));
            using var fs = File.Create(cache);
            using var gz = new GZipStream(fs, CompressionLevel.Fastest);
            JsonSerializer.Serialize(gz, idx._types.ToList());
        }
        catch { }

        idx.BuildMs = sw.ElapsedMilliseconds;
        lock (Gate) Shared[version] = idx;
        return idx;
    }

    private static void ReadTypes(string path, ModTypeIndex idx)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return;
            var md = pe.GetMetadataReader();
            foreach (var h in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(h);
                var ns = md.GetString(td.Namespace);
                var name = md.GetString(td.Name);
                if (name == "<Module>" || name.StartsWith("<", StringComparison.Ordinal)) continue;
                idx._types.Add(ns.Length > 0 ? ns + "." + name : name);
            }
        }
        catch { }
    }
}
