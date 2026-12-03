using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RimworldLoadoutServer.Services;

/// <summary>一份 DLL 里读出来的一条补丁记录：补的是谁、用哪种方式补。</summary>
public sealed class HarmonyEntry
{
    public string Target { get; set; } = "";
    public List<string> Kinds { get; set; } = new();
}

/// <summary>
/// 从程序集元数据里读 [HarmonyPatch] 目标，不加载程序集、不执行任何代码。
/// 只认特性写法；代码里手写 harmony.Patch(...) 的目标读不到，这是静态分析的边界。
/// 结果按「文件路径 + 大小 + 修改时间」缓存，模组没换就不用重读。
/// </summary>
public static class HarmonyMap
{
    private static readonly string[] KindNames = { "HarmonyPrefix", "HarmonyPostfix", "HarmonyTranspiler", "HarmonyFinalizer", "HarmonyReversePatch" };

    /// <summary>
    /// 批量读一组 DLL：整批只写一个缓存文件，内容按「路径 + 大小 + 修改时间」逐个比对，
    /// 没变过的直接复用。逐个文件缓存会在 1400 个 DLL 上耗掉六七秒，只为了开一堆小文件。
    /// </summary>
    public static Dictionary<string, List<HarmonyEntry>> Batch(IReadOnlyList<string> dlls, string cacheDir, string tag)
    {
        var stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dlls)
        {
            try
            {
                var fi = new FileInfo(d);
                stamps[d] = $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
            }
            catch { }
        }

        var sig = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
            string.Join("\n", stamps.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => kv.Key + "|" + kv.Value)))))[..20];

        var cache = Path.Combine(cacheDir, "index-" + tag + ".json");
        var old = new Dictionary<string, CachedDll>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(cache))
            {
                var idx = JsonSerializer.Deserialize<CacheIndex>(File.ReadAllText(cache));
                if (idx != null)
                {
                    if (idx.Sig == sig && idx.Files != null)
                        return idx.Files.ToDictionary(kv => kv.Key, kv => kv.Value.Entries ?? new List<HarmonyEntry>(), StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in idx.Files ?? new()) old[kv.Key] = kv.Value;
                }
            }
        }
        catch { }

        var result = new Dictionary<string, List<HarmonyEntry>>(StringComparer.OrdinalIgnoreCase);
        var fresh = new Dictionary<string, CachedDll>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dlls)
        {
            if (!stamps.TryGetValue(d, out var stamp)) continue;
            if (old.TryGetValue(d, out var hit) && hit.Stamp == stamp && hit.Entries != null)
            {
                result[d] = hit.Entries;
                fresh[d] = hit;
                continue;
            }
            var list = Extract(d);
            result[d] = list;
            fresh[d] = new CachedDll { Stamp = stamp, Entries = list };
        }

        try
        {
            Directory.CreateDirectory(cacheDir);
            File.WriteAllText(cache, JsonSerializer.Serialize(new CacheIndex { Sig = sig, Files = fresh }));
        }
        catch { }
        return result;
    }

    private sealed class CacheIndex
    {
        public string Sig { get; set; } = "";
        public Dictionary<string, CachedDll>? Files { get; set; }
    }

    private sealed class CachedDll
    {
        public string Stamp { get; set; } = "";
        public List<HarmonyEntry>? Entries { get; set; }
    }

    // ── 在模组 DLL 里找字符串：用来判断某个 def 是不是模组在代码里起的名字 ──

    /// <summary>
    /// 在若干 DLL 的原始字节里找这些名字，返回「名字 → 出处（模组名）」。
    /// 用于判定：存档里缺的 def 是不是某个模组在代码里起的名——XML 里搜不到，但名字作为字符串/常量还在 DLL 里。
    /// 同时查 UTF-16LE 和 UTF-8 两种编码：字面量在 #US 堆里是 UTF-16，const 常量在 #Blob 里是 UTF-8。
    /// </summary>
    public static Dictionary<string, string> FindInMods(IReadOnlyList<(string Dll, string Label)> dlls, IReadOnlyCollection<string> needles)
    {
        var pending = new HashSet<string>(needles, StringComparer.Ordinal);
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (dll, label) in dlls)
        {
            if (pending.Count == 0) break;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(dll); }
            catch { continue; }

            foreach (var n in pending.ToList())
            {
                if (!ContainsName(bytes, n)) continue;
                found[n] = label;
                pending.Remove(n);
            }
        }
        return found;
    }

    /// <summary>
    /// 同 <see cref="FindInMods"/>，但一个名字命中多个模组时全部返回（名字 → 出处列表，按遇到顺序）。
    /// 用来找回「补丁表里读不到、但确实在碰这个方法」的模组：它们在代码里手写 harmony.Patch(...)，
    /// 目标方法名只能以字符串形式留在 DLL 里。
    /// </summary>
    public static Dictionary<string, List<string>> FindAllInMods(IReadOnlyList<(string Dll, string Label)> dlls, IReadOnlyCollection<string> needles)
    {
        var pending = new HashSet<string>(needles, StringComparer.Ordinal);
        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (dll, label) in dlls)
        {
            if (pending.Count == 0) break;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(dll); }
            catch { continue; }

            foreach (var n in pending.ToList())
            {
                if (!ContainsName(bytes, n)) continue;
                if (!found.TryGetValue(n, out var labels)) found[n] = labels = new List<string>();
                if (!labels.Contains(label, StringComparer.OrdinalIgnoreCase)) labels.Add(label);
                // 同一个模组的多份 DLL 还要继续看，所以这里不从 pending 里删
            }
        }
        return found;
    }

    /// <summary>
    /// 该 DLL 里有没有「挂在名字像目标类型的那个类上、名字带 Transpiler」的方法。
    /// 例：AnomalyPatch 的 Patch_Pawn_RelationsTracker.Transpiler —— 它是在代码里手写 harmony.Patch 注册的，
    /// 特性扫不到，但类型名把目标带上了，可以作为「它在给这个方法写 transpiler」的旁证。
    /// 只看元数据，不加载、不执行。
    /// </summary>
    public static bool LooksLikeTranspilerOf(string dll, string targetTypeName)
    {
        if (string.IsNullOrEmpty(targetTypeName)) return false;
        try
        {
            using var fs = File.OpenRead(dll);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return false;
            var mr = pe.GetMetadataReader();
            foreach (var handle in mr.MethodDefinitions)
            {
                var md = mr.GetMethodDefinition(handle);
                var name = mr.GetString(md.Name);
                if (!name.Contains("Transpiler", StringComparison.Ordinal)) continue;
                var declType = mr.GetTypeDefinition(md.GetDeclaringType());
                var typeName = mr.GetString(declType.Name);
                if (typeName.Contains(targetTypeName, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { /* 读不了就当没有 */ }
        return false;
    }

    /// <summary>
    /// 原始字节里有没有这个名字。lenient=true 时不做标识符边界判断——.NET 的 #US 堆里字符串前面是长度前缀，
    /// 那个字节有时正好是数字字符，边界判断会把真命中判成「更长的名字」而漏掉（AnomalyPatch 就栽在这）。
    /// </summary>
    public static bool ContainsName(byte[] bytes, string name, bool lenient = false)
    {
        if (name.Length < 3) return false;
        if (lenient)
            return FindBytesRaw(bytes, Encoding.Unicode.GetBytes(name))
                || FindBytesRaw(bytes, Encoding.UTF8.GetBytes(name));
        return FindBytes(bytes, Encoding.Unicode.GetBytes(name), 2)
            || FindBytes(bytes, Encoding.UTF8.GetBytes(name), 1);
    }

    /// <summary>
    /// 这个 DLL 里到底有没有这个类型。日志说 "Could not load type 'X' from assembly 'Y'" 时，
    /// 用它区分「Y 里本来就没这个类型（编的是别的版本 / 依赖没了）」和「类型在、但它引用的东西加载不了」。
    /// </summary>
    public static bool HasType(string dll, string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return false;
        var want = fullName.Replace('/', '.').Replace('+', '.');
        try
        {
            using var fs = File.OpenRead(dll);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return false;
            var mr = pe.GetMetadataReader();
            foreach (var handle in mr.TypeDefinitions)
            {
                var td = mr.GetTypeDefinition(handle);
                var name = mr.GetString(td.Name);
                var ns = mr.GetString(td.Namespace);
                var full = ns.Length == 0 ? name : ns + "." + name;
                // 嵌套类型：TypeDefinition 只给名字，往上拼声明类型
                var outer = td.GetDeclaringType();
                var guard = 0;
                while (!outer.IsNil && guard++ < 8)
                {
                    var od = mr.GetTypeDefinition(outer);
                    var oname = mr.GetString(od.Name);
                    var ons = mr.GetString(od.Namespace);
                    full = (ons.Length == 0 ? oname : ons + "." + oname) + "." + name;
                    outer = od.GetDeclaringType();
                }
                if (string.Equals(full, want, StringComparison.Ordinal)) return true;
            }
        }
        catch { /* 读不了当作不知道，调用方用 null 表示 */ }
        return false;
    }

    /// <summary>字节级子串查找，命中后看前后是不是标识符字符，免得 BB_Bunk 命中 BB_BunkBedTripleGuest2。</summary>
    private static bool FindBytes(byte[] hay, byte[] needle, int stride)
    {
        if (needle.Length == 0 || hay.Length < needle.Length) return false;
        var first = needle[0];
        var limit = hay.Length - needle.Length;
        for (var i = 0; i <= limit; i++)
        {
            if (hay[i] != first) continue;
            var ok = true;
            for (var j = 1; j < needle.Length; j++)
            {
                if (hay[i + j] == needle[j]) continue;
                ok = false;
                break;
            }
            if (!ok) continue;
            if (HasNameCharBefore(hay, i, stride) || HasNameCharAfter(hay, i + needle.Length, stride)) continue;
            return true;
        }
        return false;
    }

    /// <summary>纯子串查找，不做任何边界判断。元数据 #US 堆里的字符串前面是长度前缀字节，
    /// 那个字节可能是数字字符，边界判断会把真命中当成「更长的名字」漏掉，所以给旁证用这条路。</summary>
    private static bool FindBytesRaw(byte[] hay, byte[] needle)
    {
        if (needle.Length == 0 || hay.Length < needle.Length) return false;
        var limit = hay.Length - needle.Length;
        for (var i = 0; i <= limit; i++)
        {
            if (hay[i] != needle[0]) continue;
            var ok = true;
            for (var j = 1; j < needle.Length; j++)
            {
                if (hay[i + j] == needle[j]) continue;
                ok = false;
                break;
            }
            if (ok) return true;
        }
        return false;
    }

    // UTF-16LE 下一个字符占 2 字节（低字节在前，ASCII 字符高字节是 0）。
    private static bool HasNameCharBefore(byte[] hay, int i, int stride) =>
        stride == 2
            ? i >= 2 && hay[i - 2] == 0 && IsNameChar(hay[i - 1])
            : i >= 1 && IsNameChar(hay[i - 1]);

    private static bool HasNameCharAfter(byte[] hay, int i, int stride) =>
        stride == 2
            ? i + 1 < hay.Length && hay[i] == 0 && IsNameChar(hay[i + 1])
            : i < hay.Length && IsNameChar(hay[i]);

    private static bool IsNameChar(byte b) =>
        (b >= (byte)'a' && b <= (byte)'z') || (b >= (byte)'A' && b <= (byte)'Z')
        || (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'_';

    private static List<HarmonyEntry> Extract(string dll)
    {
        var res = new List<HarmonyEntry>();
        try
        {
            using var fs = new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return res;
            var md = pe.GetMetadataReader();

            foreach (var th in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(th);
                string? declType = null;
                var members = new List<string>();
                var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void Take(CustomAttributeHandle ah)
                {
                    var ca = md.GetCustomAttribute(ah);
                    var attrType = AttributeName(md, ca);
                    if (attrType == null) return;

                    foreach (var k in KindNames)
                        if (attrType.EndsWith(k, StringComparison.Ordinal)) kinds.Add(k["Harmony".Length..].ToLowerInvariant());

                    if (!attrType.Contains("HarmonyPatch", StringComparison.Ordinal)) return;

                    List<string> ptypes;
                    List<List<string>> groups;
                    try
                    {
                        ptypes = CtorParamTypes(md, ca);
                        groups = ReadArgsByParam(md.GetBlobBytes(ca.Value), ptypes);
                    }
                    catch { return; }

                    for (var i = 0; i < ptypes.Count && i < groups.Count; i++)
                    {
                        var pt = ptypes[i].Replace(" ", "");
                        var g = groups[i];
                        switch (pt)
                        {
                            case "System.Type":
                                if (g.Count == 1 && CleanTypeName(g[0]) is { } t) declType = t;
                                break;
                            case "System.String":
                                if (g.Count != 1) break;
                                var s = g[0];
                                if (s.Contains('.') && !s.Contains(' '))
                                {
                                    if (CleanTypeName(s) is { } t2) declType = t2;
                                }
                                else if (s.Length > 0 && s.Length < 80) members.Add(s);
                                break;
                        }
                    }
                }

                foreach (var ah in td.GetCustomAttributes()) Take(ah);
                foreach (var mh in td.GetMethods())
                {
                    var mdef = md.GetMethodDefinition(mh);
                    // PatchAll 允许方法名直接叫 Prefix / Postfix / Transpiler，不带特性。
                    var name = md.GetString(mdef.Name);
                    foreach (var k in KindNames)
                        if (name == k["Harmony".Length..])
                            kinds.Add(k["Harmony".Length..].ToLowerInvariant());

                    foreach (var ah in mdef.GetCustomAttributes()) Take(ah);
                }

                if (declType == null || members.Count == 0) continue;
                foreach (var m in members.Distinct(StringComparer.Ordinal))
                    res.Add(new HarmonyEntry { Target = $"{declType}.{m}", Kinds = kinds.ToList() });
            }

            // ── 代码里手写的 harmony.Patch(...)：特性里看不到，只能进 IL ──
            // 先看这个程序集有没有引用 Harmony 的 Patch / PatchAll，没有就整份跳过，大部分 DLL 在这里被筛掉。
            var patchTokens = new HashSet<int>();
            foreach (var mrh in md.MemberReferences)
            {
                var mr = md.GetMemberReference(mrh);
                var nm = md.GetString(mr.Name);
                if (nm != "Patch" && nm != "PatchAll" && nm != "CreateClassProcessor") continue;
                var parent = ParentName(md, mr);
                if (parent == null || !parent.Contains("Harmony", StringComparison.Ordinal)) continue;
                patchTokens.Add(MetadataTokens.GetToken(mrh));
            }

            if (patchTokens.Count > 0)
            {
                foreach (var mh in md.MethodDefinitions)
                {
                    var mdef = md.GetMethodDefinition(mh);
                    if (mdef.RelativeVirtualAddress == 0) continue;

                    byte[]? il;
                    try { il = pe.GetMethodBody(mdef.RelativeVirtualAddress).GetILBytes(); }
                    catch { continue; }
                    if (il == null || il.Length < 6) continue;

                    var callsPatch = false;
                    for (var i = 0; i + 4 < il.Length; i++)
                    {
                        if (il[i] != 0x28 && il[i] != 0x6F) continue;   // call / callvirt
                        if (patchTokens.Contains(BitConverter.ToInt32(il, i + 1))) { callsPatch = true; break; }
                    }
                    if (!callsPatch) continue;

                    // 同一个方法体里出现的 ldtoken 就是这个补丁的目标。这不是完整 IL 解码，
                    // 只是按操作码边界找 4 字节 token，所以标成 manual，和特性读到的那批分开看。
                    for (var i = 0; i + 4 < il.Length; i++)
                    {
                        if (il[i] != 0xD0) continue;                    // ldtoken
                        if (ResolveMethod(md, BitConverter.ToInt32(il, i + 1)) is not { } t) continue;
                        res.Add(new HarmonyEntry { Target = $"{t.Type}.{t.Member}", Kinds = new List<string> { "manual" } });
                    }
                }
            }
        }
        catch { }

        // 只把 IL 扫出来的 manual 条目折进同目标的特性条目（Kinds 里多一个 manual）；
        // 特性条目彼此不合并——同一个模组对同一目标写了两个 prefix 是两条记录，不是一条。
        var final = new List<HarmonyEntry>(res.Count);
        var byTarget = new Dictionary<string, HarmonyEntry>(StringComparer.Ordinal);
        foreach (var e in res)
        {
            if (e.Kinds.Count == 1 && e.Kinds[0] == "manual")
            {
                if (byTarget.TryGetValue(e.Target, out var hit))
                {
                    if (!hit.Kinds.Contains("manual", StringComparer.OrdinalIgnoreCase)) hit.Kinds.Add("manual");
                    continue;
                }
                byTarget[e.Target] = e;
                final.Add(e);
                continue;
            }
            byTarget[e.Target] = e;
            final.Add(e);
        }
        return final;
    }

    private static string? ParentName(MetadataReader md, MemberReference mr)
    {
        try
        {
            if (mr.Parent.Kind == HandleKind.TypeReference)
            {
                var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
                return md.GetString(tr.Namespace) + "." + md.GetString(tr.Name);
            }
            if (mr.Parent.Kind == HandleKind.TypeDefinition)
            {
                var td = md.GetTypeDefinition((TypeDefinitionHandle)mr.Parent);
                return md.GetString(td.Namespace) + "." + md.GetString(td.Name);
            }
        }
        catch { }
        return null;
    }

    private static (string Type, string Member)? ResolveMethod(MetadataReader md, int token)
    {
        try
        {
            var handle = MetadataTokens.EntityHandle(token);
            if (handle.IsNil) return null;

            if (handle.Kind == HandleKind.MethodDefinition)
            {
                var m = md.GetMethodDefinition((MethodDefinitionHandle)handle);
                var t = md.GetTypeDefinition(m.GetDeclaringType());
                var type = (md.GetString(t.Namespace) + "." + md.GetString(t.Name)).Trim('.');
                return type.Length == 0 ? null : (type, md.GetString(m.Name));
            }
            if (handle.Kind == HandleKind.MemberReference)
            {
                var mr = md.GetMemberReference((MemberReferenceHandle)handle);
                var parent = ParentName(md, mr);
                if (parent == null) return null;
                return (parent.Trim('.'), md.GetString(mr.Name));
            }
        }
        catch { }
        return null;
    }

    private static string? AttributeName(MetadataReader md, CustomAttribute ca)
    {
        try
        {
            if (ca.Constructor.Kind == HandleKind.MemberReference)
            {
                var mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor);
                if (mr.Parent.Kind == HandleKind.TypeReference)
                {
                    var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
                    return md.GetString(tr.Namespace) + "." + md.GetString(tr.Name);
                }
                if (mr.Parent.Kind == HandleKind.TypeDefinition)
                {
                    var td = md.GetTypeDefinition((TypeDefinitionHandle)mr.Parent);
                    return md.GetString(td.Namespace) + "." + md.GetString(td.Name);
                }
            }
            else if (ca.Constructor.Kind == HandleKind.MethodDefinition)
            {
                var mdef = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
                var td = md.GetTypeDefinition(mdef.GetDeclaringType());
                return md.GetString(td.Namespace) + "." + md.GetString(td.Name);
            }
        }
        catch { }
        return null;
    }

    /// <summary>取特性构造函数的参数类型，按类型逐个解析 blob——属性 blob 里的数组只有个数，没有 0x1D 前缀。</summary>
    private static List<string> CtorParamTypes(MetadataReader md, CustomAttribute ca)
    {
        var provider = new NameProvider();
        try
        {
            if (ca.Constructor.Kind == HandleKind.MemberReference)
            {
                var mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor);
                return mr.DecodeMethodSignature(provider, null).ParameterTypes.ToList();
            }
            if (ca.Constructor.Kind == HandleKind.MethodDefinition)
            {
                var mdef = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
                return mdef.DecodeSignature(provider, null).ParameterTypes.ToList();
            }
        }
        catch { }
        return new List<string>();
    }

    /// <summary>按构造函数的每个参数读固定参数，保留分组，避免把方法参数类型误当成声明类型。</summary>
    private static List<List<string>> ReadArgsByParam(byte[] blob, List<string> ptypes)
    {
        var res = new List<List<string>>();
        if (blob.Length < 3 || blob[0] != 1 || blob[1] != 0) return res;
        var p = 2;

        foreach (var raw in ptypes.Take(8))
        {
            var pt = raw.Replace(" ", "");
            if (pt.EndsWith("[]", StringComparison.Ordinal)) pt = "System.Type[]";

            var group = new List<string>();
            if (p >= blob.Length) { res.Add(group); continue; }

            switch (pt)
            {
                case "System.String":
                case "System.Type":
                {
                    var s = ReadOneSerString(blob, ref p);
                    if (s == null) { res.Add(group); return res; }
                    group.Add(pt == "System.Type" ? "$T:" + s : s);
                    break;
                }
                case "System.Type[]":
                {
                    if (p + 4 > blob.Length) { res.Add(group); return res; }
                    var n = BitConverter.ToInt32(blob, p);
                    p += 4;
                    if (n < 0 || n > 32) { res.Add(group); return res; }
                    for (var k = 0; k < n; k++)
                    {
                        var s = ReadOneSerString(blob, ref p);
                        if (s == null) break;
                        group.Add("$T:" + s);
                    }
                    break;
                }
                case "System.Boolean":
                    p += 1;
                    break;
                case "HarmonyLib.MethodType":
                case "System.Int32":
                    p += 4;
                    break;
                default:
                    res.Add(group);
                    return res;
            }
            res.Add(group);
        }
        return res;
    }

    private static string? ReadOneSerString(byte[] blob, ref int p)
    {
        if (p >= blob.Length) return null;
        var b = blob[p];
        if (b == 0xFF) { p++; return null; }
        int len;
        if ((b & 0x80) == 0) { len = b; p += 1; }
        else if ((b & 0xC0) == 0x80) { if (p + 1 >= blob.Length) return null; len = ((b & 0x3F) << 8) | blob[p + 1]; p += 2; }
        else { if (p + 3 >= blob.Length) return null; len = ((b & 0x1F) << 24) | (blob[p + 1] << 16) | (blob[p + 2] << 8) | blob[p + 3]; p += 4; }
        if (len <= 0 || len > 2048 || p + len > blob.Length) return null;
        var s = Encoding.UTF8.GetString(blob, p, len);
        p += len;
        return s;
    }

    /// <summary>归一化特性里读到的类型名：去 $T: 前缀、去程序集限定、泛型实参一律不解析。</summary>
    private static string? CleanTypeName(string s)
    {
        if (s.StartsWith("$T:", StringComparison.Ordinal)) s = s[3..].Trim();
        if (s.Contains(',')) s = s[..s.IndexOf(',')].Trim();
        if (s.Length == 0) return null;
        if (s.Contains('[') || s.Contains('`')) return null;
        return s;
    }

    private sealed class NameProvider : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            genericType + "<" + string.Join(",", typeArguments) + ">";
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Boolean => "System.Boolean",
            PrimitiveTypeCode.Byte => "System.Byte",
            PrimitiveTypeCode.Char => "System.Char",
            PrimitiveTypeCode.Double => "System.Double",
            PrimitiveTypeCode.Int16 => "System.Int16",
            PrimitiveTypeCode.Int32 => "System.Int32",
            PrimitiveTypeCode.Int64 => "System.Int64",
            PrimitiveTypeCode.IntPtr => "System.IntPtr",
            PrimitiveTypeCode.Object => "System.Object",
            PrimitiveTypeCode.SByte => "System.SByte",
            PrimitiveTypeCode.Single => "System.Single",
            PrimitiveTypeCode.String => "System.String",
            PrimitiveTypeCode.TypedReference => "System.TypedReference",
            PrimitiveTypeCode.UInt16 => "System.UInt16",
            PrimitiveTypeCode.UInt32 => "System.UInt32",
            PrimitiveTypeCode.UInt64 => "System.UInt64",
            PrimitiveTypeCode.UIntPtr => "System.UIntPtr",
            PrimitiveTypeCode.Void => "System.Void",
            _ => typeCode.ToString()
        };

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var td = reader.GetTypeDefinition(handle);
            var ns = reader.GetString(td.Namespace);
            var name = reader.GetString(td.Name);
            return ns.Length > 0 ? ns + "." + name : name;
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var tr = reader.GetTypeReference(handle);
            var ns = reader.GetString(tr.Namespace);
            var name = reader.GetString(tr.Name);
            return ns.Length > 0 ? ns + "." + name : name;
        }

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
            => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}