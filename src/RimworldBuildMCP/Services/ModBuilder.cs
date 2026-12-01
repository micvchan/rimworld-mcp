using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace RimworldBuildServer.Services;

public sealed class BuildResult
{
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = "";
    public string StdErr { get; set; } = "";
    public string OutputDll { get; set; } = "";
    public string Method { get; set; } = "";
    public long DurationMs { get; set; }
    public int Errors { get; set; }
    public int Warnings { get; set; }
    /// <summary>工程自带 build.ps1 的体检结果；没有脚本时为 null。</summary>
    public ScriptReport? Script { get; set; }
    /// <summary>这次为什么走了这条路（跳过了脚本、回退了直编等）。</summary>
    public string? Note { get; set; }
}

public static class ModBuilder
{
    public static string ScriptPath(string root, string version) =>
        Path.Combine(root, "Tools", "SourceBuild.ps1");

    public static string? FindModRoot(string path)
    {
        if (!Directory.Exists(path)) return null;
        if (Directory.Exists(Path.Combine(path, "Source"))) return path;
        // 传进来的是 Source 目录
        var parent = Directory.GetParent(path)?.FullName;
        if (parent != null && File.Exists(Path.Combine(parent, "About", "About.xml"))) return parent;
        return path;
    }

    public static string? FindHarmony(string root, string version)
    {
        var candidates = new List<string>();
        var harmonyWorkshop = RimWorldPaths.HarmonyWorkshopDirOrNull;
        if (harmonyWorkshop != null)
            candidates.Add(Path.Combine(harmonyWorkshop, version, "Assemblies", "0Harmony.dll"));
        candidates.Add(Path.Combine(root, version, "Mods", RimWorldPaths.HarmonyWorkshopId, version, "Assemblies", "0Harmony.dll"));
        candidates.Add(Path.Combine(root, version, "Mods", RimWorldPaths.HarmonyWorkshopId, "Assemblies", "0Harmony.dll"));
        foreach (var c in candidates) if (File.Exists(c)) return c;
        var found = Directory.EnumerateFiles(Path.Combine(root, version, "Mods"), "0Harmony.dll", SearchOption.AllDirectories)
            .FirstOrDefault();
        return found;
    }

    /// <summary>
    /// 编译一个模组工程。
    ///
    /// 安全边界：工程根下的 build.ps1 是**可以被执行的任意代码**。模组从工坊下来
    /// 时就带着它，调用者未必知道里面写了什么。所以默认不跑 —— 走 csc 直编，
    /// 一样能出 DLL，只是不走项目脚本的安装逻辑。要跑必须显式 runProjectScript，
    /// 而脚本里出现下载/动态执行一类写法时还要再加 allowUnsafeScript。
    /// </summary>
    public static BuildResult Build(
        string root,
        string version,
        string projectPath,
        IEnumerable<string>? extraRefs = null,
        bool runProjectScript = false,
        bool allowUnsafeScript = false)
    {
        var modRoot = FindModRoot(projectPath) ?? throw new DirectoryNotFoundException(projectPath);
        var gameDir = Path.Combine(root, version);

        var buildPs1 = Path.Combine(modRoot, "build.ps1");
        if (!File.Exists(buildPs1))
            return CompileWithCsc(root, version, gameDir, modRoot, extraRefs);

        var report = ScriptGuard.Inspect(buildPs1);

        // 1) 没授权：不执行，退回直编，同时把脚本身份交出去
        if (!runProjectScript)
        {
            var r = CompileWithCsc(root, version, gameDir, modRoot, extraRefs);
            r.Script = report;
            r.Method = r.Method + " (build.ps1 未执行)";
            r.Note = "工程里有 build.ps1，为安全默认不执行。确认内容后传 runProjectScript:true 才会走项目脚本；"
                   + "本次已用 csc 直编。脚本摘要：" + ScriptGuard.Summarize(report);
            return r;
        }

        // 2) 授权了，但脚本看起来能拉取或执行外部内容：要再加一层确认
        if (report.Risk == "dangerous" && !allowUnsafeScript)
        {
            return new BuildResult
            {
                ExitCode = -3,
                Method = "blocked",
                Script = report,
                Note = "build.ps1 里有下载或动态执行的写法，已拒绝执行。"
                     + ScriptGuard.Summarize(report)
                     + "。逐行看过、确认无害后，再传 allowUnsafeScript:true。"
            };
        }

        // 3) 正常执行
        var result = RunScript(root, version, buildPs1, modRoot);
        result.Script = report;
        return result;
    }

    private static BuildResult RunScript(string root, string version, string script, string modRoot)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -GameRoot \"{Path.Combine(root, version)}\" -ProjectRoot \"{modRoot}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = modRoot,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        var exited = p.WaitForExit(180000);
        if (!exited) { try { p.Kill(true); } catch { } }
        sw.Stop();

        var result = new BuildResult
        {
            ExitCode = exited ? p.ExitCode : -2,
            StdOut = o.Result.Trim(),
            StdErr = e.Result.Trim(),
            Method = "build.ps1",
            DurationMs = sw.ElapsedMilliseconds
        };
        result.Errors = Count(result.StdOut + "\n" + result.StdErr, "error");
        result.Warnings = Count(result.StdOut + "\n" + result.StdErr, "warning");

        // 产物路径：优先从脚本输出里抓（脚本常把 DLL 装到游戏 Mods 下），再退回本地搜索
        var text = result.StdOut + "\n" + result.StdErr;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z]:\\[^\r\n""']*?\.dll"))
        {
            if (File.Exists(m.Value)) result.OutputDll = m.Value;
        }
        if (string.IsNullOrEmpty(result.OutputDll))
        {
            var dll = Directory.EnumerateFiles(modRoot, "*.dll", SearchOption.AllDirectories)
                .Where(f => f.Contains(@"\Assemblies\", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => new FileInfo(f).LastWriteTimeUtc)
                .FirstOrDefault();
            result.OutputDll = dll ?? "";
        }
        return result;
    }

    private static int Count(string text, string word)
    {
        var n = 0;
        foreach (var line in text.Split('\n'))
            if (line.Contains(word, StringComparison.OrdinalIgnoreCase) && line.Contains(": ", StringComparison.Ordinal)) n++;
        return n;
    }

    private static BuildResult CompileWithCsc(string root, string version, string gameDir, string modRoot, IEnumerable<string>? extraRefs = null)
    {
        var sdk = Directory.EnumerateDirectories(@"C:\Program Files\dotnet\sdk")
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).First();
        var csc = Path.Combine(sdk, "Roslyn", "bincore", "csc.dll");
        if (!File.Exists(csc)) throw new FileNotFoundException("找不到 csc.dll", csc);

        var sourceDir = Directory.Exists(Path.Combine(modRoot, "Source")) ? Path.Combine(modRoot, "Source") : modRoot;
        var sources = Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !f.Contains(@"\.git\"))
            .ToList();
        if (sources.Count == 0) throw new FileNotFoundException("没有找到 .cs 源文件", sourceDir);

        var refs = BuildReferences(root, version, gameDir, extraRefs);
        var outputDir = Path.Combine(RefIndex.StateDir(root), "out_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(outputDir);
        var name = Path.GetFileName(modRoot.TrimEnd('\\')) + ".dll";
        var outDll = Path.Combine(outputDir, name);

        var args = new List<string>
        {
            csc, "-nologo", "-noconfig", "-nostdlib+", "-target:library", "-langversion:latest", "-optimize+",
            "-deterministic", "-out:" + outDll
        };
        foreach (var r in refs) args.Add("-reference:" + r);
        args.AddRange(sources);

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = modRoot,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        var exited = p.WaitForExit(180000);
        if (!exited) { try { p.Kill(true); } catch { } }
        sw.Stop();

        var result = new BuildResult
        {
            ExitCode = exited ? p.ExitCode : -2,
            StdOut = o.Result.Trim(),
            StdErr = e.Result.Trim(),
            Method = "csc",
            DurationMs = sw.ElapsedMilliseconds,
            OutputDll = File.Exists(outDll) ? outDll : "",
            Errors = o.Result.Split('\n').Count(l => l.Contains(": error ", StringComparison.Ordinal)),
            Warnings = o.Result.Split('\n').Count(l => l.Contains(": warning ", StringComparison.Ordinal))
        };
        return result;
    }

    public static List<string> BuildReferences(string root, string version, string gameDir, IEnumerable<string>? extraRefs = null)
    {
        var refs = new List<string>();
        if (version.StartsWith("1.7", StringComparison.Ordinal))
        {
            foreach (var f in new[]
            {
                "System.Private.CoreLib.dll", "System.Runtime.dll", "System.Collections.dll", "System.Linq.dll",
                "System.Runtime.Extensions.dll", "System.Reflection.dll", "System.Reflection.Primitives.dll",
                "netstandard.dll", "Assembly-CSharp.dll", "UnityStubs.dll"
            })
            {
                var p = Path.Combine(gameDir, f);
                if (File.Exists(p)) refs.Add(p);
            }
        }
        else
        {
            var managed = Path.Combine(gameDir, "RimWorldWin64_Data", "Managed");
            foreach (var f in new[] { "mscorlib.dll", "System.dll", "System.Core.dll", "System.Xml.dll", "netstandard.dll", "Assembly-CSharp.dll" })
            {
                var p = Path.Combine(managed, f);
                if (File.Exists(p)) refs.Add(p);
            }
            if (Directory.Exists(managed))
                refs.AddRange(Directory.EnumerateFiles(managed, "UnityEngine*.dll"));
        }

        var harmony = FindHarmony(root, version);
        if (harmony != null) refs.Add(harmony);
        if (extraRefs != null)
            foreach (var r in extraRefs)
                if (!string.IsNullOrWhiteSpace(r) && File.Exists(r)) refs.Add(r);
        return refs;
    }
}

public sealed class ApiIssue
{
    public string Severity { get; set; } = "error";
    public string Code { get; set; } = "";
    public string Type { get; set; } = "";
    public string Member { get; set; } = "";
    public string Message { get; set; } = "";
}

public static class ApiChecker
{
    private static readonly HashSet<string> TargetAsms = new(StringComparer.OrdinalIgnoreCase);

    public static List<ApiIssue> Check(string dllPath, RefIndex index, string version)
    {
        var issues = new List<ApiIssue>();
        var targets = index.Assemblies
            .Select(a => Path.GetFileNameWithoutExtension(a))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var pe = new PEReader(fs);
        if (!pe.HasMetadata) return issues;
        var md = pe.GetMetadataReader();
        var provider = new NameProvider();

        // 1) 类型引用：目标程序集里有、但索引里没有的类型 = 运行期 TypeLoadException
        var missingTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var h in md.TypeReferences)
        {
            var tr = md.GetTypeReference(h);
            var asm = ResolveAssembly(md, tr.ResolutionScope);
            if (asm == null || !targets.Contains(asm)) continue;

            var ns = md.GetString(tr.Namespace);
            var name = md.GetString(tr.Name);
            if (name.StartsWith("<", StringComparison.Ordinal)) continue;
            var full = ns.Length > 0 ? ns + "." + name : name;
            if (index.HasType(full)) continue;
            if (missingTypes.ContainsKey(full)) continue;
            missingTypes[full] = asm;
            issues.Add(new ApiIssue
            {
                Severity = "error",
                Code = "missing_type",
                Type = full,
                Member = "",
                Message = $"{asm} 里没有类型 {full}（运行时会 TypeLoadException / 静态构造失败）"
            });
        }

        // 2) 成员引用：类型在、成员名不在 = MissingMethodException / MissingFieldException
        foreach (var h in md.MemberReferences)
        {
            var mr = md.GetMemberReference(h);
            if (mr.Parent.Kind != HandleKind.TypeReference) continue;
            var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
            var asm = ResolveAssembly(md, tr.ResolutionScope);
            if (asm == null || !targets.Contains(asm)) continue;

            var ns = md.GetString(tr.Namespace);
            var tn = md.GetString(tr.Name);
            var typeFull = ns.Length > 0 ? ns + "." + tn : tn;
            if (!index.HasType(typeFull)) continue;      // 类型缺失已单独报

            var member = md.GetString(mr.Name);
            if (member.StartsWith(".", StringComparison.Ordinal)) continue;

            var (arity, typeSig) = MethodShape(md, mr, provider);

            // ① 参数个数 + 参数类型全对上
            if (arity >= 0 && typeSig != null && index.HasSignatureDeep(typeFull, member, arity, typeSig)) continue;
            // ② 名字在、参数个数对，但参数类型不同
            if (arity >= 0 && index.HasArityDeep(typeFull, member, arity))
            {
                var sigs = index.Signatures(typeFull, member);
                issues.Add(new ApiIssue
                {
                    Severity = "error",
                    Code = "parameter_type_mismatch",
                    Type = typeFull,
                    Member = member,
                    Message = $"{typeFull}.{member} 的参数类型变了：本 DLL 调 ({typeSig})，目标版本是 {string.Join(" / ", sigs)}，运行时会 MissingMethodException"
                });
                continue;
            }
            // ③ 名字在、参数个数不同
            if (index.HasAnySignatureDeep(typeFull, member))
            {
                issues.Add(new ApiIssue
                {
                    Severity = "error",
                    Code = "signature_mismatch",
                    Type = typeFull,
                    Member = member,
                    Message = $"{typeFull}.{member} 存在但参数个数不一致（本 DLL 按 {arity} 个参数调用，目标版本是 {string.Join(" / ", index.Signatures(typeFull, member))}）"
                });
                continue;
            }
            if (arity < 0 && index.HasMemberDeep(typeFull, member)) continue;
            if (index.HasMemberDeep(typeFull, member)) continue;   // 字段/属性名命中

            issues.Add(new ApiIssue
            {
                Severity = "error",
                Code = "missing_member",
                Type = typeFull,
                Member = member,
                Message = $"{typeFull} 上找不到成员 {member}（运行时会 MissingMethodException / MissingFieldException）"
            });
        }

        return issues
            .GroupBy(i => i.Code + "|" + i.Type + "|" + i.Member)
            .Select(g => g.First())
            .OrderBy(i => i.Code)
            .ThenBy(i => i.Type)
            .ToList();
    }

    private static string? ResolveAssembly(MetadataReader md, EntityHandle scope)
    {
        if (scope.Kind == HandleKind.AssemblyReference)
            return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
        return null;
    }

    /// <summary>解出调用点的参数个数与参数类型；字段引用等解不出来时返回 (-1, null)。</summary>
    private static (int arity, string? types) MethodShape(MetadataReader md, MemberReference mr, NameProvider provider)
    {
        try
        {
            var sig = mr.DecodeMethodSignature(provider, null);
            return (sig.ParameterTypes.Length, string.Join(",", sig.ParameterTypes));
        }
        catch { return (-1, null); }
    }
}

