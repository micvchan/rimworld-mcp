using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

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
    /// <summary>走了 csproj 时的工程文件；目录直编时为 null。</summary>
    public string? ProjectFile { get; set; }
    /// <summary>实际参与编译的源文件，相对模组根。</summary>
    public List<string> Sources { get; set; } = new();
    /// <summary>实际引用的程序集（绝对路径）。</summary>
    public List<string> References { get; set; } = new();
    public string AssemblyName { get; set; } = "";
    /// <summary>编译前就发现的问题，例如 extraRefs 路径不存在、csproj 里的 HintPath 解析不到。</summary>
    public List<string> Warnings_ { get; set; } = new();
}

public sealed class BuildPlan
{
    public string ProjectFile { get; set; } = "";
    public string AssemblyName { get; set; } = "";
    public List<string> Sources { get; set; } = new();
    public List<string> ReferencePaths { get; set; } = new();
    public List<string> ProjectReferences { get; set; } = new();
}

public static class ModBuilder
{
    public static string ScriptPath(string root, string version) =>
        Path.Combine(root, "Tools", "SourceBuild.ps1");

    public static string? FindModRoot(string path)
    {
        // 直接传 .csproj：从它所在目录往上找 About/About.xml
        if (File.Exists(path) && path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            var startDir = Path.GetDirectoryName(Path.GetFullPath(path));
            for (var d = startDir; d != null; d = Directory.GetParent(d)?.FullName)
                if (File.Exists(Path.Combine(d, "About", "About.xml"))) return d;
            return startDir;
        }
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
        bool allowUnsafeScript = false,
        string? projectFile = null)
    {
        var modRoot = FindModRoot(projectPath) ?? throw new DirectoryNotFoundException(projectPath);
        var gameDir = Path.Combine(root, version);

        var buildPs1 = Path.Combine(modRoot, "build.ps1");
        if (!File.Exists(buildPs1))
            return CompileWithCsc(root, version, gameDir, modRoot, extraRefs, projectFile);

        var report = ScriptGuard.Inspect(buildPs1);

        // 1) 没授权：不执行，退回直编，同时把脚本身份交出去
        if (!runProjectScript)
        {
            var r = CompileWithCsc(root, version, gameDir, modRoot, extraRefs, projectFile);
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

    private static BuildResult CompileWithCsc(string root, string version, string gameDir, string modRoot,
        IEnumerable<string>? extraRefs = null, string? projectFile = null)
    {
        var sdk = Directory.EnumerateDirectories(@"C:\Program Files\dotnet\sdk")
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).First();
        var csc = Path.Combine(sdk, "Roslyn", "bincore", "csc.dll");
        if (!File.Exists(csc)) throw new FileNotFoundException("找不到 csc.dll", csc);

        var warnings = new List<string>();

        // 1) 工程定义优先：多工程布局里"目录即程序集"会编错东西（把 CLI 的 Main 一起塞进游戏 DLL）
        BuildPlan? plan;
        if (!string.IsNullOrWhiteSpace(projectFile))
        {
            plan = ReadProjectFile(projectFile!, modRoot, warnings, gameDir);
        }
        else
        {
            plan = AutoDetectProject(modRoot, warnings, out var refuse, gameDir);
            // 多个 csproj 又不指定工程：拒绝编译，不猜。编出来的错产物会被原样装进游戏，
            // 比编译失败难发现得多 —— "没走成工程定义"不等于"编对了"。
            if (refuse != null)
                return new BuildResult { ExitCode = -4, Method = "refused", Note = refuse, Warnings_ = warnings };
        }

        List<string> sources;
        string asmName;
        if (plan != null)
        {
            sources = plan.Sources;
            asmName = plan.AssemblyName;
            if (plan.ProjectReferences.Count > 0)
                warnings.Add("project-refs-not-built: " + string.Join("; ", plan.ProjectReferences)
                    + " 没有参与编译。多工程要拆开编，或用 Compile Include 共享源码（单一源码双编译）。");
        }
        else
        {
            var sourceDir = Directory.Exists(Path.Combine(modRoot, "Source")) ? Path.Combine(modRoot, "Source") : modRoot;
            sources = Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !f.Contains(@"\.git\"))
                .ToList();
            asmName = Path.GetFileName(modRoot.TrimEnd('\\'));
        }
        if (sources.Count == 0) throw new FileNotFoundException("没有找到 .cs 源文件", modRoot);

        // 2) 引用：框架全量 + 游戏程序集覆盖 + Harmony + 工程 HintPath + extraRefs，按简单名去重（后加覆盖先加）
        var refs = BuildReferences(root, version, gameDir, extraRefs, warnings);
        var byName = refs.ToDictionary(r => Path.GetFileName(r)!, StringComparer.OrdinalIgnoreCase);
        if (plan != null)
            foreach (var r in plan.ReferencePaths)
                if (File.Exists(r)) byName[Path.GetFileName(r)] = r;
        refs = byName.Values.ToList();

        var outputDir = Path.Combine(RefIndex.StateDir(root), "out_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(outputDir);
        var outDll = Path.Combine(outputDir, asmName + ".dll");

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

        var cscText = o.Result + "\n" + e.Result;
        var result = new BuildResult
        {
            ExitCode = exited ? p.ExitCode : -2,
            StdOut = o.Result.Trim(),
            StdErr = e.Result.Trim(),
            Method = "csc",
            DurationMs = sw.ElapsedMilliseconds,
            OutputDll = File.Exists(outDll) ? outDll : "",
            // csc 本地化后不一定带 "文件 : "，认 "error CSxxxx" 本身
            Errors = System.Text.RegularExpressions.Regex.Matches(cscText, @"\berror CS\d{4}", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count,
            Warnings = System.Text.RegularExpressions.Regex.Matches(cscText, @"\bwarning CS\d{4}", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count,
            ProjectFile = plan?.ProjectFile,
            AssemblyName = asmName,
            Sources = sources.Select(s => Path.GetRelativePath(modRoot, s)).ToList(),
            References = refs,
            Warnings_ = warnings
        };
        return result;
    }

    /// <summary>
    /// csproj 里能决定"编什么、叫什么、引谁"的三样东西：Compile（含通配与 Remove）、AssemblyName、
    /// Reference/HintPath。读不懂的地方只记 warning，不猜。SDK 默认通配（没写 &lt;Compile&gt; 的工程）按目录递归。
    /// </summary>
    private static BuildPlan? ReadProjectFile(string csproj, string modRoot, List<string> warnings, string? gameDir = null)
    {
        if (!File.Exists(csproj))
        {
            warnings.Add("missing-project-file: " + csproj + " 不存在，回退目录直编");
            return null;
        }
        XDocument doc;
        try { doc = XDocument.Load(csproj); }
        catch (Exception ex)
        {
            warnings.Add("project-file-unreadable: " + ex.Message + "，回退目录直编");
            return null;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(csproj))!;
        var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
        string? Val(string name) => doc.Descendants(ns + name).FirstOrDefault()?.Value?.Trim();

        var plan = new BuildPlan
        {
            ProjectFile = Path.GetFullPath(csproj),
            AssemblyName = Val("AssemblyName") is { Length: > 0 } an ? an : Path.GetFileNameWithoutExtension(csproj)
        };

        var includes = doc.Descendants(ns + "Compile")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => v != null).Select(v => v!).ToList();
        var removes = doc.Descendants(ns + "Compile")
            .Select(e => e.Attribute("Remove")?.Value)
            .Where(v => v != null).Select(v => v!).ToList();

        // 只关心本项目自己的 .cs；ProjectReference 只登记不递归（那是另一个产物）
        var picked = new List<string>();
        foreach (var inc in includes) picked.AddRange(ResolveGlob(dir, inc));
        if (includes.Count == 0 && Val("EnableDefaultCompileItems") != "false")
            picked.AddRange(Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\")));

        foreach (var rem in removes)
        {
            var drop = new HashSet<string>(ResolveGlob(dir, rem), StringComparer.OrdinalIgnoreCase);
            picked.RemoveAll(f => drop.Contains(f));
        }
        plan.Sources = picked.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var r in doc.Descendants(ns + "Reference"))
        {
            var hint = r.Element(ns + "HintPath")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(hint)) continue;
            // 只展开 $(GameDir)：这是本工具的已知量，其余 MSBuild 属性不猜
            if (gameDir != null)
                hint = Regex.Replace(hint!, @"\$\(GameDir\)", gameDir.Replace("\\", "\\\\"), RegexOptions.IgnoreCase);
            if (hint!.Contains("$("))
            {
                warnings.Add("unresolved-hintpath: " + hint + "（含 MSBuild 属性，工具不展开；请用 extraRefs 补）");
                continue;
            }
            var p = Path.GetFullPath(Path.Combine(dir, hint.Replace('\\', Path.DirectorySeparatorChar)));
            if (File.Exists(p)) plan.ReferencePaths.Add(p);
            else warnings.Add("missing-refs: csproj HintPath 指向的 " + p + " 不存在");
        }

        foreach (var pr in doc.Descendants(ns + "ProjectReference"))
            if (pr.Attribute("Include")?.Value is { Length: > 0 } inc2) plan.ProjectReferences.Add(inc2);

        foreach (var pkg in doc.Descendants(ns + "PackageReference"))
            if (pkg.Attribute("Include")?.Value is { Length: > 0 } pkgName)
                warnings.Add("package-ref-ignored: " + pkgName + "（工具不解析 NuGet；走 extraRefs 补 DLL）");

        if (plan.Sources.Count == 0)
            warnings.Add("no-sources-in-project: " + plan.ProjectFile + " 没解析出任何 .cs，检查 Compile Include 的通配");
        return plan;
    }

    /// <summary>
    /// projectFile 没给时，只在恰好一个工程时才自动采用。多个 csproj 就把名字交回去拒绝编译：
    /// 这种布局下按目录直编一定是错的产物（共享库被两边 Include，CLI 的 Main 会进游戏程序集），
    /// 而错产物能装进游戏、能跑起来，只是行为不对 —— 比编译失败难发现得多。
    /// </summary>
    private static BuildPlan? AutoDetectProject(string modRoot, List<string> warnings, out string? refuse, string? gameDir = null)
    {
        refuse = null;
        var found = Directory.EnumerateFiles(modRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .ToList();
        if (found.Count == 0) return null;
        if (found.Count > 1)
        {
            refuse = "目录下有 " + found.Count + " 个 csproj（" + string.Join(", ", found.Select(Path.GetFileName))
                + "），没有指定 projectFile，已拒绝编译。这种布局按目录直编会把所有 .cs 编成一个 DLL"
                + "（共享源码被多个工程 Include 时，CLI 的 Main 会一起进游戏程序集），产物能加载但行为是错的。"
                + "要编哪个工程就把它的 .csproj 路径传给 projectFile（或直接作为 projectPath）。"
                + "只有一个工程的模组不受影响，仍按目录直编。";
            warnings.Add("refused-multiple-projects: " + string.Join(", ", found));
            return null;
        }
        return ReadProjectFile(found[0], modRoot, warnings, gameDir);
    }

    /// <summary>MSBuild 风格通配：`..\Shared\*.cs`、`**\*.cs`、`?`。返回绝对路径。</summary>
    private static IEnumerable<string> ResolveGlob(string baseDir, string pattern)
    {
        var p = pattern.Replace('/', '\\').Trim();
        var star = p.IndexOfAny(new[] { '*', '?' });
        if (star < 0)
        {
            var direct = Path.GetFullPath(Path.Combine(baseDir, p));
            return File.Exists(direct) ? new[] { direct } : Array.Empty<string>();
        }

        var lastSep = p.LastIndexOf('\\', star);
        var dirPart = lastSep < 0 ? "" : p.Substring(0, lastSep);
        var filePart = lastSep < 0 ? p : p.Substring(lastSep + 1);
        var rootDir = Path.GetFullPath(Path.Combine(baseDir, dirPart.Length == 0 ? "." : dirPart));
        if (!Directory.Exists(rootDir)) return Array.Empty<string>();

        var recursive = dirPart.Contains("**");
        var regex = new Regex("^" + Regex.Escape(filePart).Replace(@"\*", "[^\\\\]*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase);
        return Directory.EnumerateFiles(rootDir, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .Where(f => regex.IsMatch(Path.GetFileName(f)));
    }

    /// <summary>读 DLL 的 AssemblyName（不进游戏、不加载程序集）。读不出来返回 null。</summary>
    public static string? ReadAssemblyName(string dllPath)
    {
        try
        {
            using var fs = File.OpenRead(dllPath);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata) return null;
            var md = pe.GetMetadataReader();
            if (!md.IsAssembly) return null;
            return md.GetString(md.GetAssemblyDefinition().Name);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[builder] 读 AssemblyName 失败 {dllPath}: {ex.Message}");
            return null;
        }
    }

    public static List<string> BuildReferences(string root, string version, string gameDir, IEnumerable<string>? extraRefs = null,
        List<string>? warnings = null)
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) return;
            byName[Path.GetFileName(p)] = p;
        }

        if (version.StartsWith("1.7", StringComparison.Ordinal))
        {
            // 框架全量：只在游戏目录里挑十来个文件名，"using System.Text.Json" 就编不过。
            // 先铺参考程序集，再用游戏自带的实现程序集覆盖同名项。
            var framework = FrameworkReferenceAssemblies(out var searched);
            if (framework.Count == 0)
                warnings?.Add("missing-refs: 没找到 .NET 参考程序集目录（试过 " + string.Join("; ", searched)
                    + "），只剩游戏自带的那几个引用；用到 System.Text.Json 一类会报 CS0234/CS1069。");
            foreach (var f in framework) Add(f);

            foreach (var f in new[]
            {
                "System.Private.CoreLib.dll", "System.Runtime.dll", "System.Collections.dll", "System.Linq.dll",
                "System.Runtime.Extensions.dll", "System.Reflection.dll", "System.Reflection.Primitives.dll",
                "netstandard.dll", "Assembly-CSharp.dll", "UnityStubs.dll"
            })
                Add(Path.Combine(gameDir, f));

            // 1.7 把 Unity / Steamworks 一类的程序集直接放在游戏根目录，不引它们就等着 CS0246。
            // 但根目录同时躺着 zlib.dll、steam_api64.dll 这类原生库，当引用喂给 csc 会 CS0009，所以只挑托管程序集。
            if (Directory.Exists(gameDir))
                foreach (var f in Directory.EnumerateFiles(gameDir, "*.dll", SearchOption.TopDirectoryOnly))
                    if (IsManagedAssembly(f)) Add(f);
        }
        else
        {
            var managed = Path.Combine(gameDir, "RimWorldWin64_Data", "Managed");
            foreach (var f in new[] { "mscorlib.dll", "System.dll", "System.Core.dll", "System.Xml.dll", "netstandard.dll", "Assembly-CSharp.dll" })
                Add(Path.Combine(managed, f));
            if (Directory.Exists(managed))
                foreach (var f in Directory.EnumerateFiles(managed, "UnityEngine*.dll")) Add(f);
        }

        Add(FindHarmony(root, version));
        if (extraRefs != null)
            foreach (var r in extraRefs)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                if (File.Exists(r)) Add(r);
                else warnings?.Add("missing-refs: extraRefs 里的 " + r + " 不存在，已跳过");
            }
        return byName.Values.ToList();
    }

    /// <summary>
    /// .NET 参考程序集：优先 packs\Microsoft.NETCore.App.Ref\&lt;ver&gt;\ref\net*，退到 shared\Microsoft.NETCore.App\&lt;ver&gt;。
    /// 目标框架取最高的一个；找不到返回空列表，由调用方落 missing-refs 警告。
    /// </summary>
    private static List<string> FrameworkReferenceAssemblies(out List<string> searched)
    {
        searched = new List<string>();
        var roots = new List<string>();
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } dr) roots.Add(dr);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        roots.Add(Path.Combine(home, ".dotnet-sdk10"));
        roots.Add(Path.Combine(home, ".dotnet"));
        roots.Add(@"C:\Program Files\dotnet");

        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var packs = Path.Combine(r, "packs", "Microsoft.NETCore.App.Ref");
            if (Directory.Exists(packs))
            {
                searched.Add(packs);
                var best = NewestDir(packs);
                if (best != null)
                {
                    // 布局是 <ver>\ref\net10.0；<ver> 下还有 analyzers/data，不能直接扫
                    var refDir = NewestDir(Path.Combine(best, "ref"), "net*");
                    if (refDir != null)
                    {
                        var dlls = Directory.EnumerateFiles(refDir, "*.dll").Where(IsManagedAssembly).ToList();
                        if (dlls.Count > 0) return dlls;
                    }
                }
            }
            var shared = Path.Combine(r, "shared", "Microsoft.NETCore.App");
            if (Directory.Exists(shared))
            {
                searched.Add(shared);
                var best = NewestDir(shared);
                if (best != null)
                {
                    // 运行时目录里混着 coreclr.dll、clrjit.dll 这类原生库，只能挑托管程序集
                    var dlls = Directory.EnumerateFiles(best, "*.dll").Where(IsManagedAssembly).ToList();
                    if (dlls.Count > 0) return dlls;
                }
            }
        }
        return new List<string>();
    }

    /// <summary>托管程序集？游戏根目录混着 zlib/steam_api64 这类原生库，不能一股脑当引用。</summary>
    private static bool IsManagedAssembly(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            return pe.HasMetadata && pe.GetMetadataReader().IsAssembly;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[builder] 判不了是不是托管程序集，跳过 {path}: {ex.Message}");
            return false;
        }
    }

    private static string? NewestDir(string parent, string pattern = "*") =>
        Directory.Exists(parent)
            ? Directory.EnumerateDirectories(parent, pattern)
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            : null;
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

