using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace RimworldBuildServer.Services;

public static class ModChecks
{
    private static readonly string[] ShortNamespaces =
        { "RimWorld", "Verse", "Verse.AI", "Verse.Graphics", "Verse.Sound", "UnityEngine" };

    private static bool IsGameType(string full) =>
        full.StartsWith("RimWorld.", StringComparison.Ordinal) ||
        full.StartsWith("Verse.", StringComparison.Ordinal) ||
        full.StartsWith("UnityEngine.", StringComparison.Ordinal) ||
        full.StartsWith("Unity.", StringComparison.Ordinal);

    /// <summary>把源码里的短名（Pawn）解析成全名（Verse.Pawn）。</summary>
    public static string? Resolve(RefIndex idx, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Contains('<') || name.Contains('`')) return null;
        if (idx.HasType(name)) return name;
        var hits = idx.SearchTypes("." + name, 8).Where(t => t.EndsWith("." + name, StringComparison.Ordinal)).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    // ── 1. XML 里写死的 Class 名 ─────────────────────────────────────────────
    private static readonly Regex XmlClassRx = new(
        @"(?:^|[\s<""])(Class|thingClass|hediffClass|workerClass|compClass|driverClass|verbClass|placeWorkerClass|designationClass|tickerClass|thinkNodeClass|effecterClass|worldObjectClass)\s*=\s*""([^""]+)""",
        RegexOptions.Compiled);

    public static List<ApiIssue> CheckXml(string modRoot, RefIndex idx, ModTypeIndex? modTypes = null)
    {
        var issues = new List<ApiIssue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(modRoot, "*.xml", SearchOption.AllDirectories)
                .Where(f => !f.Contains(@"\.git\"))
                .Take(20000)
                .ToList();
        }
        catch (Exception ex)
        {
            // 枚举失败必须留痕：返回空列表会让调用方以为"这个模组没有 XML 类名问题"
            issues.Add(new ApiIssue
            {
                Severity = "warning",
                Code = "scan-failed",
                Message = $"无法枚举 {modRoot} 下的 XML：{ex.GetType().Name}: {ex.Message}"
            });
            return issues;
        }

        foreach (var file in files)
        {
            string[] lines;
            try { lines = File.ReadAllLines(file); } catch { continue; }

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.IndexOf("Class", StringComparison.Ordinal) < 0) continue;

                foreach (Match m in XmlClassRx.Matches(line))
                {
                    var raw = m.Groups[2].Value.Trim();
                    if (raw.Length == 0 || raw.Contains(' ') || raw.Contains('[')) continue;

                    // 短名（PatchOperationAdd 这种）：按游戏常用命名空间与模组类型后缀兜底
                    if (!raw.Contains('.'))
                    {
                        var shortOk = ShortNamespaces.Any(ns => idx.HasType(ns + "." + raw))
                                      || (modTypes != null && modTypes.HasSuffix("." + raw));
                        if (shortOk) continue;
                    }

                    var full = raw;
                    if (!IsGameType(full))
                    {
                        if (modTypes == null || modTypes.Has(full)) continue;

                        var ns = full.Contains('.') ? full[..full.LastIndexOf('.')] : full;
                        var knownNs = modTypes.HasAnyNamespace(ns);
                        if (!seen.Add("xml|" + full)) continue;
                        issues.Add(new ApiIssue
                        {
                            Severity = knownNs ? "error" : "warn",
                            Code = knownNs ? "xml_missing_class" : "xml_unresolved_class",
                            Type = full,
                            Member = "",
                            Message = $"{Path.GetFileName(file)}:{i + 1} 的 {m.Groups[1].Value}=\"{raw}\" 在已装模组的 DLL 里找不到" +
                                      (knownNs
                                          ? "——同命名空间下别的类型都在，说明这个类型被删或改名了，这条 Def 会加载失败"
                                          : "——可能是别的模组的类型，或还没编译过，需人工确认")
                        });
                        continue;
                    }

                    if (!idx.HasType(full))
                    {
                        var key = "xml|" + full;
                        if (!seen.Add(key)) continue;
                        issues.Add(new ApiIssue
                        {
                            Severity = "error",
                            Code = "xml_missing_class",
                            Type = full,
                            Member = "",
                            Message = $"{Path.GetFileName(file)}:{i + 1} 的 {m.Groups[1].Value}=\"{raw}\" 在目标版本里不存在，这个 Def 会加载失败（红字 / 整条 Def 被丢）"
                        });
                    }
                }

                // <li>Verse.Something</li> 这种 <classes> 写法
                var li = Regex.Match(line, @"<li>\s*([A-Za-z_][\w\.]*\.[A-Za-z_]\w*)\s*</li>");
                if (li.Success)
                {
                    var full = li.Groups[1].Value;
                    if (IsGameType(full) && !idx.HasType(full))
                    {
                        var key = "xml|" + full;
                        if (seen.Add(key))
                            issues.Add(new ApiIssue
                            {
                                Severity = "error",
                                Code = "xml_missing_class",
                                Type = full,
                                Member = "",
                                Message = $"{Path.GetFileName(file)}:{i + 1} 的 <li>{full}</li> 类型在目标版本里不存在"
                            });
                    }
                }
            }
        }

        return issues;
    }

    // ── 2. Harmony 特性里的字符串目标（从 IL 读特性 blob）───────────────────
    public static List<ApiIssue> CheckHarmonyTargets(string dllPath, RefIndex idx)
    {
        var issues = new List<ApiIssue>();
        try
        {
            using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return issues;
            var md = pe.GetMetadataReader();

            // Harmony 允许把目标拆成多个 [HarmonyPatch] 叠在同一个类/方法上：
            //   [HarmonyPatch(typeof(X))] [HarmonyPatch("Method")] [HarmonyPatch(new[]{typeof(int)})]
            // 也可能只写 new[]{typeof(...)}。所以先按 owner 聚合再统一判定，
            // 否则会把参数类型数组（System.Type[]）里的类型误当成声明类型。
            var byOwner = new Dictionary<int, List<(List<string> Ptypes, List<List<string>> Groups)>>();

            void Collect(int ownerToken, CustomAttributeHandle ah)
            {
                var ca = md.GetCustomAttribute(ah);
                var attrType = AttributeName(md, ca);
                if (attrType == null || !attrType.Contains("HarmonyPatch", StringComparison.Ordinal)) return;

                var ptypes = CtorParamTypes(md, ca);
                List<List<string>> groups;
                try { groups = ReadArgsByParam(md.GetBlobBytes(ca.Value), ptypes); }
                catch { return; }

                if (!byOwner.TryGetValue(ownerToken, out var list))
                {
                    list = new List<(List<string>, List<List<string>>)>();
                    byOwner[ownerToken] = list;
                }
                list.Add((ptypes, groups));
            }

            foreach (var th in md.TypeDefinitions)
                foreach (var ah in md.GetTypeDefinition(th).GetCustomAttributes())
                    Collect(MetadataTokens.GetToken(th), ah);
            foreach (var mh in md.MethodDefinitions)
                foreach (var ah in md.GetMethodDefinition(mh).GetCustomAttributes())
                    Collect(MetadataTokens.GetToken(mh), ah);

            foreach (var kv in byOwner)
            {
                string? declType = null;
                var member = "";
                var argTypes = new List<string>();

                foreach (var (ptypes, groups) in kv.Value)
                {
                    for (var i = 0; i < ptypes.Count && i < groups.Count; i++)
                    {
                        var pt = ptypes[i].Replace(" ", "");
                        if (pt.EndsWith("[]", StringComparison.Ordinal)) pt = "System.Type[]";
                        var g = groups[i];

                        switch (pt)
                        {
                            case "System.Type":
                                if (g.Count == 1)
                                {
                                    var t = CleanTypeName(g[0]);
                                    if (t != null) declType = t;
                                }
                                break;
                            case "System.Type[]":
                                foreach (var s in g)
                                {
                                    var t = CleanTypeName(s);
                                    if (t != null) argTypes.Add(t);
                                }
                                break;
                            case "System.String":
                                if (g.Count == 1)
                                {
                                    var s = g[0];
                                    // 字符串写法两种：完整类型名（带命名空间）或单纯的方法名
                                    if (s.Contains('.') && !s.Contains(' '))
                                    {
                                        var t = CleanTypeName(s);
                                        if (t != null) declType = t;
                                    }
                                    else if (member.Length == 0) member = s;
                                }
                                break;
                        }
                    }
                }

                if (declType == null || member.Length == 0) continue;
                if (!IsGameType(declType)) continue;

                if (!idx.HasType(declType))
                {
                    issues.Add(new ApiIssue
                    {
                        Severity = "error",
                        Code = "harmony_missing_type",
                        Type = declType,
                        Member = member,
                        Message = $"[HarmonyPatch(typeof({declType}), \"{member}\")] 的目标类型在目标版本里不存在，补丁会 Patch 失败"
                    });
                    continue;
                }

                if (argTypes.Count > 0)
                {
                    var joined = string.Join(",", argTypes);
                    if (!idx.HasSignatureDeep(declType, member, argTypes.Count, joined))
                    {
                        var sigs = idx.Signatures(declType, member);
                        if (sigs.Count > 0)
                        {
                            issues.Add(new ApiIssue
                            {
                                Severity = "error",
                                Code = "harmony_signature_mismatch",
                                Type = declType,
                                Member = member,
                                Message = $"[HarmonyPatch] 补丁按 ({joined}) 找 {declType}.{member}，目标版本只有 {string.Join(" / ", sigs)}，Patch 会失败"
                            });
                            continue;
                        }
                    }
                    else continue;
                }

                if (!idx.HasMemberDeep(declType, member))
                {
                    issues.Add(new ApiIssue
                    {
                        Severity = "error",
                        Code = "harmony_missing_member",
                        Type = declType,
                        Member = member,
                        Message = $"[HarmonyPatch] 要补的 {declType}.{member} 在目标版本里找不到，运行时会报 \"undefined method\""
                    });
                }
            }
        }
        catch { }
        return issues;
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

    /// <summary>
    /// 按构造函数的每个参数读固定参数，返回「与 ptypes 一一对应」的分组。
    /// 分组很关键：System.Type 是声明类型，System.Type[] 是方法参数类型，两者的 blob 都展开成 $T:xxx，
    /// 只有保留分组才能分辨，否则会把参数类型当成声明的类。
    /// </summary>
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
                    return res;   // 不认识就停，已读到的照用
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

    // ── 3. 源码里的反射字符串（typeof 强引用 IL 已覆盖，这里补字符串形式）──
    private static readonly Regex[] SourcePatterns =
    {
        new(@"AccessTools\.(?:Declared)?(?:Method|Field|Property)\s*\(\s*typeof\s*\(\s*([\w\.]+)\s*\)\s*,\s*""([^""]+)""", RegexOptions.Compiled),
        new(@"HarmonyPatch\s*\(\s*typeof\s*\(\s*([\w\.]+)\s*\)\s*,\s*""([^""]+)""", RegexOptions.Compiled),
        new(@"AccessTools\.(?:Declared)?(?:Method|Field|Property)\s*\(\s*""([\w\.]+)""\s*,\s*""([^""]+)""", RegexOptions.Compiled),
        new(@"AccessTools\.(?:TypeByName|Method)\s*\(\s*""([\w\.]+)""\s*\)", RegexOptions.Compiled)
    };

    private static readonly Regex TypeStringRx = new(@"(?:Type\.GetType|AccessTools\.TypeByName)\s*\(\s*""([\w\.]+)""", RegexOptions.Compiled);

    public static List<ApiIssue> CheckSource(string modRoot, RefIndex idx)
    {
        var issues = new List<ApiIssue>();
        var src = Path.Combine(modRoot, "Source");
        var dir = Directory.Exists(src) ? src : modRoot;

        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\")).ToList(); }
        catch (Exception ex)
        {
            issues.Add(new ApiIssue
            {
                Severity = "warning",
                Code = "scan-failed",
                Message = $"无法枚举 {dir} 下的源码：{ex.GetType().Name}: {ex.Message}"
            });
            return issues;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            string[] lines;
            try { lines = File.ReadAllLines(file); } catch { continue; }

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//")) continue;

                foreach (var rx in SourcePatterns)
                {
                    foreach (Match m in rx.Matches(line))
                    {
                        var decl = Resolve(idx, m.Groups[1].Value);
                        var member = m.Groups[2].Value;
                        if (decl == null || !idx.HasType(decl)) continue;
                        if (idx.HasMemberDeep(decl, member)) continue;

                        var key = "src|" + decl + "." + member;
                        if (!seen.Add(key)) continue;
                        issues.Add(new ApiIssue
                        {
                            Severity = "error",
                            Code = "reflection_missing_member",
                            Type = decl,
                            Member = member,
                            Message = $"{Path.GetFileName(file)}:{i + 1} 反射调用的 {decl}.{member} 在目标版本里不存在（运行时 null / Patch 失败）"
                        });
                    }
                }

                foreach (Match m in TypeStringRx.Matches(line))
                {
                    var name = m.Groups[1].Value;
                    var full = Resolve(idx, name);
                    if (full == null || idx.HasType(full)) continue;
                    var key = "srctype|" + full;
                    if (!seen.Add(key)) continue;
                    issues.Add(new ApiIssue
                    {
                        Severity = "warn",
                        Code = "reflection_missing_type",
                        Type = full,
                        Member = "",
                        Message = $"{Path.GetFileName(file)}:{i + 1} 反射按名字取类型 {full}，目标版本里查不到（可能是别的模组的类型，需人工确认）"
                    });
                }
            }
        }
        return issues;
    }

    public static List<ApiIssue> CheckAll(string modRoot, string dllPath, RefIndex idx, ModTypeIndex? modTypes = null)
    {
        var all = new List<ApiIssue>();
        all.AddRange(ApiChecker.Check(dllPath, idx, idx.Version));
        all.AddRange(CheckHarmonyTargets(dllPath, idx));
        all.AddRange(CheckXml(modRoot, idx, modTypes));
        all.AddRange(CheckSource(modRoot, idx));
        return Dedup(all);
    }

    public static List<ApiIssue> Dedup(List<ApiIssue> issues) =>
        issues.GroupBy(i => i.Code + "|" + i.Type + "|" + i.Member)
              .Select(g => g.First())
              .OrderByDescending(i => i.Severity == "error")
              .ThenBy(i => i.Code).ThenBy(i => i.Type)
              .ToList();
}


