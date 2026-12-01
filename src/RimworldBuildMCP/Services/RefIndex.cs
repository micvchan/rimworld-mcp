using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

namespace RimworldBuildServer.Services;

/// <summary>目标版本程序集的类型/成员索引，用来在编译后预测 MissingMethod / TypeLoad。</summary>
public sealed class RefIndex
{
    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal); // 类型全名 → \u0001 分隔的成员名
    private readonly Dictionary<string, string> _bases = new(StringComparer.Ordinal); // 类型全名 → 基类全名
    private static readonly Dictionary<string, RefIndex> Shared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static readonly NameProvider Provider = new();

    public string Version { get; private set; } = "";
    public int TypeCount => _types.Count;
    public long BuildMs { get; private set; }
    public List<string> Assemblies { get; } = new();
    public bool FromCache { get; private set; }

    public static string StateDir(string root) => Path.Combine(root, "_State", "build");
    public static string CachePath(string root, string version) => Path.Combine(StateDir(root), $"refindex_{version}.json.gz");

    public bool HasType(string full) => _types.ContainsKey(full);

    public List<string> Members(string full)
    {
        if (!_types.TryGetValue(full, out var blob)) return new List<string>();
        return blob.Split('\u0001', StringSplitOptions.RemoveEmptyEntries).Distinct().OrderBy(x => x).ToList();
    }

    public List<string> SearchTypes(string keyword, int limit)
    {
        return _types.Keys
            .Where(k => k.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k.Length).ThenBy(k => k)
            .Take(limit).ToList();
    }

    public bool HasMember(string typeFull, string member)
    {
        if (!_types.TryGetValue(typeFull, out var blob)) return false;
        if (blob.Length == 0) return true;   // 无成员的类型（标记接口）一律放行
        return blob.Contains("\u0001" + member + "\u0001", StringComparison.Ordinal)
            || blob.Contains("\u0001" + member + "#", StringComparison.Ordinal);
    }

    /// <summary>方法按参数个数比对（索引里方法存成 name#arity#参数类型）。</summary>
    public bool HasArity(string typeFull, string member, int arity)
    {
        if (!_types.TryGetValue(typeFull, out var blob)) return false;
        return blob.Contains("\u0001" + member + "#" + arity + "#", StringComparison.Ordinal);
    }

    /// <summary>参数个数与参数类型都对上才算命中。</summary>
    public bool HasSignature(string typeFull, string member, int arity, string types)
    {
        if (!_types.TryGetValue(typeFull, out var blob)) return false;
        return blob.Contains("\u0001" + member + "#" + arity + "#" + types + "\u0001", StringComparison.Ordinal);
    }

    public bool HasSignatureDeep(string typeFull, string member, int arity, string types) =>
        Walk(typeFull, t => HasSignature(t, member, arity, types));

    /// <summary>列出该名字在目标版本里所有的签名（用于提示“官方现在是这些重载”）。</summary>
    public List<string> Signatures(string typeFull, string member)
    {
        if (!_types.TryGetValue(typeFull, out var blob)) return new List<string>();
        return blob.Split('\u0001', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.StartsWith(member + "#", StringComparison.Ordinal))
            .Distinct().Take(8).ToList();
    }

    public bool HasAnySignature(string typeFull, string member)
    {
        if (!_types.TryGetValue(typeFull, out var blob)) return false;
        return blob.Contains("\u0001" + member + "#", StringComparison.Ordinal);
    }

    /// <summary>沿基类链查找成员，避免把继承来的属性当成缺失。</summary>
    public bool HasMemberDeep(string typeFull, string member) => Walk(typeFull, t => HasMember(t, member));

    public bool HasArityDeep(string typeFull, string member, int arity) => Walk(typeFull, t => HasArity(t, member, arity));

    public bool HasAnySignatureDeep(string typeFull, string member) => Walk(typeFull, t => HasAnySignature(t, member));

    private bool Walk(string start, Func<string, bool> test)
    {
        var cur = start;
        for (var depth = 0; depth < 12 && cur != null; depth++)
        {
            if (test(cur)) return true;
            cur = _bases.TryGetValue(cur, out var b) ? b : null;
        }
        return false;
    }

    public static List<string> ResolveTargetDlls(string gameDir, string version)
    {
        var list = new List<string>();
        if (version.StartsWith("1.7", StringComparison.Ordinal) || !Directory.Exists(Path.Combine(gameDir, "RimWorldWin64_Data")))
        {
            // 1.7：新引擎把 Assembly-CSharp / UnityStubs 放在游戏根目录
            foreach (var f in new[] { "Assembly-CSharp.dll", "UnityStubs.dll" })
            {
                var p = Path.Combine(gameDir, f);
                if (File.Exists(p)) list.Add(p);
            }
        }
        else
        {
            var managed = Path.Combine(gameDir, "RimWorldWin64_Data", "Managed");
            foreach (var f in new[] { "Assembly-CSharp.dll" })
            {
                var p = Path.Combine(managed, f);
                if (File.Exists(p)) list.Add(p);
            }
            if (Directory.Exists(managed))
                list.AddRange(Directory.EnumerateFiles(managed, "UnityEngine*.dll"));
        }
        return list;
    }

    public static RefIndex Build(string root, string gameDir, string version, bool force = false)
    {
        lock (Gate)
            if (!force && Shared.TryGetValue(version, out var hit)) return hit;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = new RefIndex { Version = version };
        var cachePath = CachePath(root, version);

        var dlls = ResolveTargetDlls(gameDir, version);
        idx.Assemblies.AddRange(dlls.Select(Path.GetFileName)!);

        if (!force && File.Exists(cachePath))
        {
            try
            {
                using var fs = File.OpenRead(cachePath);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                var cached = JsonSerializer.Deserialize<CacheDoc>(gz);
                if (cached?.v == 4 && cached.t != null)
                {
                    foreach (var kv in cached.t) idx._types[kv.Key] = kv.Value;
                    if (cached.b != null) foreach (var kv in cached.b) idx._bases[kv.Key] = kv.Value;
                    idx.FromCache = true;
                    idx.BuildMs = sw.ElapsedMilliseconds;
                    lock (Gate) Shared[version] = idx;
                    return idx;
                }
            }
            catch { }
        }

        foreach (var dll in dlls) ReadAssembly(dll, idx);

        try
        {
            Directory.CreateDirectory(StateDir(root));
            using var fs = File.Create(cachePath);
            using var gz = new GZipStream(fs, CompressionLevel.Fastest);
            JsonSerializer.Serialize(gz, new CacheDoc { v = 4, t = idx._types, b = idx._bases });
        }
        catch { }

        idx.BuildMs = sw.ElapsedMilliseconds;
        lock (Gate) Shared[version] = idx;
        return idx;
    }

    private static void ReadAssembly(string path, RefIndex idx)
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
                if (td.GetDeclaringType().IsNil == false) continue;   // 嵌套类型跳过

                var full = ns.Length > 0 ? ns + "." + name : name;
                var sb = new StringBuilder(64);
                foreach (var mh in td.GetMethods())
                {
                    var m = md.GetMethodDefinition(mh);
                    var mn = md.GetString(m.Name);
                    var arity = 0;
                    var types = "";
                    try
                    {
                        foreach (var ph in m.GetParameters())
                            if (md.GetParameter(ph).SequenceNumber > 0) arity++;
                        var sig = m.DecodeSignature(Provider, null);
                        types = string.Join(",", sig.ParameterTypes);
                    }
                    catch { }
                    sb.Append('\u0001').Append(mn).Append('#').Append(arity).Append('#').Append(types).Append('\u0001');
                }
                foreach (var fh in td.GetFields())
                {
                    var f = md.GetFieldDefinition(fh);
                    sb.Append('\u0001').Append(md.GetString(f.Name)).Append('\u0001');
                }
                foreach (var ph in td.GetProperties())
                {
                    var p = md.GetPropertyDefinition(ph);
                    sb.Append('\u0001').Append(md.GetString(p.Name)).Append('\u0001');
                }
                idx._types[full] = sb.ToString();

                if (td.BaseType.Kind == HandleKind.TypeReference)
                {
                    var bt = md.GetTypeReference((TypeReferenceHandle)td.BaseType);
                    var bns = md.GetString(bt.Namespace);
                    var bn = md.GetString(bt.Name);
                    if (!bn.StartsWith("<", StringComparison.Ordinal))
                        idx._bases[full] = bns.Length > 0 ? bns + "." + bn : bn;
                }
            }
        }
        catch { }
    }

    private sealed class CacheDoc
    {
        public int v { get; set; }
        public Dictionary<string, string>? t { get; set; }
        public Dictionary<string, string>? b { get; set; }
    }
}


