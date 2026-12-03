using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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
        }
        catch { }
        return res;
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
