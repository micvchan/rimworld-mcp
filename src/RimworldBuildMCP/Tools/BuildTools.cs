using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using RimworldBuildServer.Services;

namespace RimworldBuildServer.Tools;

[McpServerToolType]
public static class BuildTools
{
    private static readonly JsonSerializerOptions J = new() { WriteIndented = true };
    private static string Root => RimWorldPaths.Root;
    private static string DefVersion => Environment.GetEnvironmentVariable("RIMWORLD_VERSION") ?? "1.7";
    private static string S(string? v) => string.IsNullOrWhiteSpace(v) ? DefVersion : v!;

    private static string Err(string code, string msg, object? extra = null) =>
        JsonSerializer.Serialize(new { ok = false, error = code, message = msg, extra }, J);

    [McpServerTool, Description("自检。报告解析到的游戏根目录、Steam、创意工坊、本地模组目录，各版本目录是否存在，以及哪些环境变量生效。第一次使用先跑这个。")]
    public static string config()
    {
        object Probe(string? path) => path == null
            ? new { path = (string?)null, exists = false }
            : new { path = (string?)path, exists = Directory.Exists(path) };

        var root = RimWorldPaths.Root;
        var steam = RimWorldPaths.SteamRootOrNull;

        var versions = new List<object>();
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(d);
                if (name.Length < 2 || name[0] != '1' || name.Contains('-')) continue;
                versions.Add(new
                {
                    version = name,
                    dir = d,
                    hasMods = Directory.Exists(Path.Combine(d, "Mods")),
                    hasSaveData = Directory.Exists(Path.Combine(d + "-SaveData")) ||
                                  Directory.Exists(Path.Combine(root, name + "-SaveData")),
                    hasAssembly = File.Exists(Path.Combine(d, "Assembly-CSharp.dll")) ||
                                  File.Exists(Path.Combine(d, "RimWorldWin64_Data", "Managed", "Assembly-CSharp.dll"))
                });
            }
        }
        catch { }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            root,
            steam,
            workshop = steam == null ? null : Path.Combine(steam, "steamapps", "workshop", "content", RimWorldPaths.WorkshopAppId),
            harmonyWorkshop = RimWorldPaths.HarmonyWorkshopDirOrNull,
            localMods = Probe(RimWorldPaths.LocalModsDir),
            modsDev = Probe(Path.Combine(root, "ModsDev")),
            stateDir = Path.Combine(root, "_State", "build"),
            defaultVersion = DefVersion,
            env = new
            {
                RIMWORLD_ROOT = Environment.GetEnvironmentVariable("RIMWORLD_ROOT"),
                RIMWORLD_STEAM = Environment.GetEnvironmentVariable("RIMWORLD_STEAM"),
                RIMWORLD_MODS = Environment.GetEnvironmentVariable("RIMWORLD_MODS"),
                RIMWORLD_VERSION = Environment.GetEnvironmentVariable("RIMWORLD_VERSION")
            },
            versions
        }, J);
    }

    [McpServerTool, Description("列出本机带源码的 RimWorld 模组工程（有 Source/*.cs 或 build.ps1），标出源码文件数、是否有构建脚本、已安装的 DLL 与源码修改时间差。用来在批量编译前先看清有哪些工程。")]
    public static string list_projects(
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("额外的搜索根目录（可选）")] string? extraDir = null,
        [Description("是否把 1.7/Mods 下带源码的工坊模组也列出来（默认 false，只列 ModsDev 与本地自建）")] bool includeGameMods = false,
        [Description("返回条数上限，默认 60")] int limit = 60)
    {
        var ver = S(version);
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(extraDir)) roots.Add(extraDir!);
        if (includeGameMods) roots.Add(Path.Combine(Root, ver, "Mods"));
        roots.Add(Path.Combine(Root, "ModsDev"));
        var localMods = RimWorldPaths.LocalModsDir;
        if (localMods != null) roots.Add(localMods);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<object>();

        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root); } catch { continue; }
            foreach (var dir in dirs)
            {
                var src = Path.Combine(dir, "Source");
                var hasSource = Directory.Exists(src) && Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Any();
                var hasScript = File.Exists(Path.Combine(dir, "build.ps1")) || File.Exists(Path.Combine(dir, "Build.ps1"));
                if (!hasSource && !hasScript) continue;
                if (!seen.Add(dir)) continue;

                var csCount = hasSource
                    ? Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Count(f => !f.Contains(@"\obj\"))
                    : 0;
                var dlls = Directory.Exists(Path.Combine(dir, "Assemblies"))
                    ? Directory.EnumerateFiles(Path.Combine(dir, "Assemblies"), "*.dll").Select(Path.GetFileName).ToList()
                    : new List<string?>();

                var newestSrc = hasSource
                    ? Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Max(f => new FileInfo(f).LastWriteTimeUtc)
                    : DateTime.MinValue;
                var newestDll = dlls.Count > 0
                    ? Directory.EnumerateFiles(Path.Combine(dir, "Assemblies"), "*.dll").Max(f => new FileInfo(f).LastWriteTimeUtc)
                    : DateTime.MinValue;

                items.Add(new
                {
                    name = Path.GetFileName(dir),
                    path = dir,
                    csFiles = csCount,
                    buildScript = hasScript,
                    dlls = dlls.Where(d => d != null).ToList(),
                    sourceNewerThanDll = newestSrc > newestDll
                });
            }
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            count = items.Count,
            shown = Math.Min(items.Count, Math.Max(1, limit)),
            projects = items.Take(Math.Max(1, limit))
        }, J);
    }

    [McpServerTool, Description("编译一个模组工程。默认不执行工程里的 build.ps1（那是任意代码，工坊模组也可能带），用 csc 直编到 _State\\build\\out_<时间戳>\\。给了 projectFile（或 projectPath 直接给 .csproj）就按工程定义编：只编 <Compile> 列的源文件、按 <AssemblyName> 命名产物、按 <HintPath> 引程序集；多工程布局下必须走这条路。目录下有多个 csproj 又没指定工程时**拒绝编译**（exitCode -4），不猜——按目录直编会把 CLI 的 Main 一起塞进游戏 DLL，产物能加载但行为是错的。只有一个 csproj 的模组自动用它，一个都没有就按目录直编。引用默认吃全量 .NET 参考程序集 + 游戏程序集；确实需要项目自己的安装逻辑时传 runProjectScript:true。可顺带跑 api_check。")]
    public static string build_mod(
        [Description("工程目录（模组根，或其下 Source 目录），也可以直接传 .csproj 路径")] string projectPath,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("额外引用的程序集，分号分隔的绝对路径。写兼容补丁时要用：调用别的模组的类型（例如复用它的判定逻辑）就得把它的 DLL 引进来")] string? extraRefs = null,
        [Description("指定 .csproj（绝对路径）。留空则在目录下自动找：恰好一个才用，多个会警告并回退目录直编")] string? projectFile = null,
        [Description("编译后立即做 API 静态检查，默认 true")] bool checkApi = true,
        [Description("是否执行工程自带的 build.ps1。默认 false —— 执行脚本等于执行任意代码。先看返回里的 script 字段再决定")] bool runProjectScript = false,
        [Description("脚本里检测到下载/动态执行写法时，是否仍然执行。默认 false。只在已经逐行看过脚本、确认无害时打开")] bool allowUnsafeScript = false)
    {
        var ver = S(version);
        try
        {
            // 不在这里滤掉不存在的路径：交给 ModBuilder 记 missing-refs，静默跳过等于假装引用齐了
            var extra = string.IsNullOrWhiteSpace(extraRefs)
                ? null
                : extraRefs!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // projectPath 直接给 .csproj 时视为 projectFile
            var csproj = projectFile;
            if (string.IsNullOrWhiteSpace(csproj) && projectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                csproj = projectPath;
            var res = ModBuilder.Build(Root, ver, projectPath, extra, runProjectScript, allowUnsafeScript, csproj);
            var payload = new Dictionary<string, object?>
            {
                ["ok"] = res.ExitCode == 0,
                ["version"] = ver,
                ["method"] = res.Method,
                ["exitCode"] = res.ExitCode,
                ["durationMs"] = res.DurationMs,
                ["errors"] = res.Errors,
                ["warnings"] = res.Warnings,
                ["outputDll"] = res.OutputDll,
                ["assemblyName"] = res.AssemblyName,
                ["projectFile"] = res.ProjectFile,
                ["sourceCount"] = res.Sources.Count,
                ["sources"] = res.Sources.Take(200),
                ["referenceCount"] = res.References.Count,
                ["references"] = res.References.Select(Path.GetFileName).Take(60),
                ["buildWarnings"] = res.Warnings_.Take(30),
                ["stdout"] = Truncate(res.StdOut, 4000),
                ["stderr"] = Truncate(res.StdErr, 2000),
                ["note"] = res.Note,
                ["script"] = res.Script is null ? null : new
                {
                    path = res.Script.Path,
                    exists = res.Script.Exists,
                    bytes = res.Script.Bytes,
                    lines = res.Script.Lines,
                    sha256 = res.Script.Sha256,
                    risk = res.Script.Risk,
                    executed = runProjectScript && res.Method == "build.ps1",
                    findings = res.Script.Findings.Take(12)
                }
            };

            if (res.Method == "blocked")
                payload["hint"] = "build.ps1 被判为会拉取/执行外部内容，未执行。先看 script.findings 里的行，确认无害后再传 allowUnsafeScript:true；"
                                + "不想跑脚本就维持默认（csc 直编），功能不受影响。";
            else if (res.Method.StartsWith("refused", StringComparison.Ordinal))
                payload["hint"] = "没编：多工程布局又没指定工程，拒绝猜。把要编的那个 .csproj 传给 projectFile（或直接作为 projectPath）再调一次。";
            else if (res.ExitCode != 0)
                payload["hint"] = "编译失败：先看 stdout 里的 CS 错误行；引用缺失优先检查 build.ps1 的 -HarmonyDll 路径与版本目录。";

            if (checkApi && res.ExitCode == 0 && !string.IsNullOrEmpty(res.OutputDll))
            {
                var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);
                var modRoot0 = ModBuilder.FindModRoot(projectPath) ?? projectPath;
                var issues = ModChecks.CheckAll(modRoot0, res.OutputDll, idx, ModTypeIndex.Build(Root, ver));
                payload["apiCheck"] = new { count = issues.Count, indexTypes = idx.TypeCount, fromCache = idx.FromCache, issues = issues.Take(60) };
                if (issues.Count > 0)
                    payload["hint"] = "编译通过但 API 检查有缺失成员/类型，进游戏会炸；先按 issues 里的类型与成员名对照 version 源码改。";
            }

            return JsonSerializer.Serialize(payload, J);
        }
        catch (Exception ex)
        {
            return Err("build_failed", ex.Message, new { projectPath, version = ver });
        }
    }

    [McpServerTool, Description("对一个已编译的 DLL（或整个模组工程）做 API 静态检查。给 projectPath 时是四项全查：IL 类型/成员引用、HarmonyPatch 字符串目标、XML 里写死的 Class 名、源码里的反射字符串；只给 dllPath 时查 IL 引用 + Harmony 目标。相当于不启动游戏就预测 TypeLoadException / MissingMethodException / Patch 失败 / Def 加载失败。")]
    public static string api_check(
        [Description("待检查的 DLL 绝对路径；留空则用 projectPath 下的产物")] string? dllPath = null,
        [Description("工程目录（给了就同时查 XML 与源码，dllPath 为空时用它定位 Assemblies 下的 DLL）")] string? projectPath = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("重建目标程序集索引（游戏更新后用），默认 false")] bool rebuildIndex = false)
    {
        var ver = S(version);
        try
        {
            var modRoot = string.IsNullOrWhiteSpace(projectPath) ? null : (ModBuilder.FindModRoot(projectPath!) ?? projectPath);
            var dll = dllPath;
            if (string.IsNullOrWhiteSpace(dll) && modRoot != null)
            {
                var asmDir = Path.Combine(modRoot, "Assemblies");
                if (Directory.Exists(asmDir))
                    dll = Directory.EnumerateFiles(asmDir, "*")
                        .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                                    || f.EndsWith(".rimunity", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => new FileInfo(f).LastWriteTimeUtc).FirstOrDefault();
            }

            var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver, rebuildIndex);

            List<ApiIssue> issues;
            if (!string.IsNullOrWhiteSpace(dll) && File.Exists(dll))
                issues = modRoot != null ? ModChecks.CheckAll(modRoot, dll!, idx, ModTypeIndex.Build(Root, ver)) : ModChecks.Dedup(
                    ApiChecker.Check(dll!, idx, ver).Concat(ModChecks.CheckHarmonyTargets(dll!, idx)).ToList());
            else if (modRoot != null)
                issues = ModChecks.Dedup(ModChecks.CheckXml(modRoot, idx, ModTypeIndex.Build(Root, ver)).Concat(ModChecks.CheckSource(modRoot, idx)).ToList());
            else
                return Err("dll_not_found", "找不到待检查的 DLL，请传 dllPath 或带 Assemblies 的 projectPath", new { dllPath, projectPath });

            var errors = issues.Count(i => i.Severity == "error");

            return JsonSerializer.Serialize(new
            {
                ok = errors == 0,
                version = ver,
                dll = dll ?? "",
                project = modRoot ?? "",
                scopes = modRoot != null
                    ? new[] { "il_refs", "harmony_targets", "xml_classes", "source_reflection" }
                    : new[] { "il_refs", "harmony_targets" },
                indexTypes = idx.TypeCount,
                indexAssemblies = idx.Assemblies,
                indexMs = idx.BuildMs,
                fromCache = idx.FromCache,
                issueCount = issues.Count,
                errorCount = errors,
                warnCount = issues.Count - errors,
                byCode = issues.GroupBy(i => i.Code).ToDictionary(g => g.Key, g => g.Count()),
                issues = issues.Take(150)
            }, J);
        }
        catch (Exception ex)
        {
            return Err("api_check_failed", ex.Message);
        }
    }

    [McpServerTool, Description("整包体检：对模组目录跑 XML Class 名、源码反射、Harmony 目标、DLL 引用四项，不需要先编译。适合上手一个陌生的移植包之前先看它跟当前版本差在哪。")]
    public static string check_mod(
        [Description("模组目录")] string modDir,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("同时检查 Assemblies 下的 DLL，默认 true")] bool includeDll = true)
    {
        var ver = S(version);
        try
        {
            if (!Directory.Exists(modDir)) return Err("mod_dir_not_found", modDir);
            var health = ModHealth(modDir, ver, includeDll);

            return JsonSerializer.Serialize(new
            {
                ok = health.ErrorCount == 0,
                version = ver,
                mod = modDir,
                dllsChecked = health.DllsChecked,
                issueCount = health.Issues.Count,
                errorCount = health.ErrorCount,
                byCode = health.ByCode,
                issues = health.Issues.Take(150)
            }, J);
        }
        catch (Exception ex)
        {
            return Err("check_mod_failed", ex.Message);
        }
    }

    /// <summary>check_mod 的本体。dev_cycle 装完机也要用同一套口径，所以抽出来共用。</summary>
    internal static (List<ApiIssue> Issues, int ErrorCount, object ByCode, int DllsChecked) ModHealth(string modDir, string ver, bool includeDll)
    {
        var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);

        var issues = new List<ApiIssue>();
        issues.AddRange(ModChecks.CheckXml(modDir, idx, ModTypeIndex.Build(Root, ver)));
        issues.AddRange(ModChecks.CheckSource(modDir, idx));

        var dllsChecked = 0;
        if (includeDll)
        {
            foreach (var dll in Directory.EnumerateFiles(modDir, "*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                                     || f.EndsWith(".rimunity", StringComparison.OrdinalIgnoreCase))
                         .Take(40))
            {
                if (!dll.Contains(@"\Assemblies\", StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileNameWithoutExtension(dll);
                if (name.Equals("0Harmony", StringComparison.OrdinalIgnoreCase)) continue;
                dllsChecked++;
                issues.AddRange(ApiChecker.Check(dll, idx, ver));
                issues.AddRange(ModChecks.CheckHarmonyTargets(dll, idx));
            }
        }

        issues = ModChecks.Dedup(issues);
        return (issues, issues.Count(i => i.Severity == "error"),
            issues.GroupBy(i => i.Code).ToDictionary(g => g.Key, g => g.Count()), dllsChecked);
    }

    [McpServerTool, Description("把编译产物安装进目标的 Assemblies 目录，先备份同名旧 DLL 再覆盖，装完回读元数据确认可加载，最后把这只 DLL 的旧备份收到最近 3 个（.bak_ 每装一次留一个，不收就堆成山；同目录别的 DLL 与其它文件不碰）。必须传 confirm=true 才会真正写盘。")]
    public static string install_dll(
        [Description("源 DLL 绝对路径")] string dllPath,
        [Description("目标模组目录（会写入其 Assemblies 子目录）")] string targetModDir,
        [Description("目标文件名（不含扩展名，默认沿用源文件名）")] string? renameTo = null,
        [Description("必须为 true 才执行写入")] bool confirm = false)
    {
        if (!confirm)
            return Err("confirmation_required", "安装会覆盖模组 Assemblies 下的同名 DLL。确认改的是对的工程后再传 confirm=true。", new { dllPath, targetModDir });

        try
        {
            if (!File.Exists(dllPath)) return Err("dll_not_found", dllPath);
            if (!Directory.Exists(targetModDir)) return Err("mod_dir_not_found", targetModDir);

            var asmDir = Path.Combine(targetModDir, "Assemblies");
            Directory.CreateDirectory(asmDir);
            var name = string.IsNullOrWhiteSpace(renameTo) ? Path.GetFileNameWithoutExtension(dllPath) : renameTo!;
            var dest = Path.Combine(asmDir, name + ".dll");

            string? backup = null;
            if (File.Exists(dest))
            {
                backup = dest + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                File.Copy(dest, backup, true);
            }
            File.Copy(dllPath, dest, true);

            var check = ApiChecker.Check(dest, RefIndex.Build(Root, Path.Combine(Root, DefVersion), DefVersion), DefVersion);

            // 「这个 DLL 是不是这个模组该有的那个」：RimWorld 只按文件名加载，名字对了就不会因为
            // 程序集名不同而拒绝——但人会被误导（里面其实是别的工程的产物）。这里只报 warning，不拦。
            var asmName = ModBuilder.ReadAssemblyName(dest);
            var nameMismatch = asmName != null && !asmName.Equals(name, StringComparison.OrdinalIgnoreCase);
            var pkg = AboutPackageId(targetModDir);
            var prune = BackupPruner.Prune(dest);

            var warnings = new List<string>();
            if (nameMismatch)
                warnings.Add("assembly-name-mismatch: 文件叫 " + name + ".dll，里面的 AssemblyName 是 " + asmName
                             + "。游戏按文件名加载不会报错，但说明装的是别的工程的产物；确认 renameTo 传对。");
            if (prune.Warning != null) warnings.Add(prune.Warning);

            return JsonSerializer.Serialize(new
            {
                ok = true,
                installed = dest,
                backup,
                sizeBytes = new FileInfo(dest).Length,
                assemblyName = asmName,
                fileName = name,
                packageId = pkg,
                postInstallMissing = check.Count,
                prunedBackups = prune.Removed,
                keptBackups = prune.KeptNames,
                warnings,
                note = check.Count > 0
                    ? "装上的 DLL 仍缺类型/成员，进游戏会炸，先回滚"
                    : (nameMismatch ? "DLL 引用在目标版本里全部能解析（程序集名与文件名不一致，见 warnings）" : "DLL 引用在目标版本里全部能解析")
            }, J);
        }
        catch (Exception ex)
        {
            return Err("install_failed", ex.Message);
        }
    }
    /// <summary>About.xml 里的 packageId，读不到就返回 null（只做展示，不参与判定）。</summary>
    internal static string? AboutPackageId(string modDir)
    {
        try
        {
            var about = Path.Combine(modDir, "About", "About.xml");
            if (!File.Exists(about)) return null;
            var doc = System.Xml.Linq.XDocument.Load(about);
            return doc.Root?.Element("packageId")?.Value?.Trim() ?? doc.Descendants("packageId").FirstOrDefault()?.Value?.Trim();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[install] 读 About.xml 失败 {modDir}: {ex.Message}");
            return null;
        }
    }

    [McpServerTool, Description("批量审计整机所有模组 DLL：按文件 hash 缓存，只重查变过的那些，输出按严重度排序的清单并写一份 CSV。用于「刚更新了一批模组，哪些会炸」。第一次跑会慢（要扫上百个 DLL），之后命中缓存是秒级。")]    public static string audit_mods(
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("只返回有问题的（默认 true）")] bool onlyProblems = true,
        [Description("返回条数上限，默认 40")] int top = 40,
        [Description("额外的搜索根目录（可选）")] string? extraDir = null,
        [Description("是否同时校验 Harmony 目标方法，默认 true；关掉更快")] bool harmony = true,
        [Description("只检查与目标版本匹配的目录（如 1.7 下的 Assemblies），避免把 1.6 的旧 DLL 一起报错，默认 true")] bool strictVersion = true)
    {
        var ver = S(version);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (items, fromCache, checkedNow, auditMs, skipped) = Audit.Run(Root, ver, extraDir, harmony, strictVersion);

        var all = items
            .OrderByDescending(i => i.Errors)
            .ThenByDescending(i => i.Warnings)
            .ThenBy(i => i.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var shown = onlyProblems
            ? all.Where(i => i.Errors > 0 || i.Warnings > 0).ToList()
            : all;

        var csv = Audit.WriteCsv(Audit.CsvPath(Root, ver), all);

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            dllCount = items.Count,
            skippedOtherVersions = skipped,
            fromCache,
            checkedNow,
            withErrors = items.Count(i => i.Errors > 0),
            withWarnings = items.Count(i => i.Errors == 0 && i.Warnings > 0),
            clean = items.Count(i => i.Errors == 0 && i.Warnings == 0),
            errorsTotal = items.Sum(i => i.Errors),
            warningsTotal = items.Sum(i => i.Warnings),
            auditMs,
            totalMs = sw.ElapsedMilliseconds,
            csv,
            byCode = items.SelectMany(i => i.ByCode)
                          .GroupBy(k => k.Key)
                          .Select(g => new { code = g.Key, count = g.Sum(x => x.Value) })
                          .OrderByDescending(x => x.count).ToList(),
            items = shown.Take(top).Select(i => new
            {
                packageId = i.PackageId,
                mod = i.Mod,
                errors = i.Errors,
                warnings = i.Warnings,
                byCode = i.ByCode,
                samples = i.Samples,
                dll = i.Dll
            })
        }, J);
    }


    [McpServerTool, Description("跨工具归因：把日志里「找不到类型」的报错，反查成「哪个模组引用了它、谁应该定义它、那个模组有没有启用」。可以直接贴报错文本，也能读日志文件。把 rimworld-log 的结果接到 rimworld-build 的静态扫描上。")]
    public static string diagnose(
        [Description("报错文本或日志片段（与 logPath 二选一）")] string? errorText = null,
        [Description("日志文件路径（与 errorText 二选一）")] string? logPath = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("最多分析多少个类型，默认 20")] int maxTypes = 20,
        [Description("额外的搜索根目录（可选）")] string? extraDir = null)
    {
        var ver = S(version);
        var text = errorText ?? "";
        if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(logPath))
        {
            if (!File.Exists(logPath))
                return Err("log_not_found", "日志文件不存在：" + logPath);
            try
            {
                var fi = new FileInfo(logPath);
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var take = (int)Math.Min(fi.Length, 8 * 1024 * 1024);
                if (fi.Length > take) fs.Seek(fi.Length - take, SeekOrigin.Begin);
                using var sr = new StreamReader(fs);
                text = sr.ReadToEnd();
            }
            catch (Exception ex)
            {
                return Err("log_read_failed", ex.Message);
            }
        }

        if (string.IsNullOrWhiteSpace(text))
            return Err("no_input", "给 errorText 或 logPath 其中一个，例如把 rimworld-log 里某条 error 的样例栈贴进来。");

        var types = Diagnose.ExtractTypes(text, Math.Clamp(maxTypes, 1, 40));
        if (types.Count == 0)
            return Err("no_type_found", "没从文本里认出类型名。贴完整的异常行（含 Could not load type 之类）更稳。");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);
        var targets = types.ToHashSet(StringComparer.Ordinal);

        var (dlls, _, _) = Audit.Dlls(Root, ver, extraDir, true);
        var dllToMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dlls)
        {
            var pkg = Audit.PackageIdOf(d);
            dllToMod[d] = pkg.Length > 0 ? pkg : new DirectoryInfo(Path.GetDirectoryName(d)!).Parent?.Name ?? Path.GetFileNameWithoutExtension(d);
        }

        var modRoots = new List<string> { Path.Combine(Root, ver, "Mods"), Path.Combine(Root, "Mods") };
        var localMods = RimWorldPaths.LocalModsDir;
        if (localMods != null) modRoots.Add(localMods);
        if (!string.IsNullOrWhiteSpace(extraDir)) modRoots.Add(extraDir!);

        var dllRefs = Diagnose.ScanDlls(dlls, targets, dllToMod);
        var xmlRefs = Diagnose.ScanXml(modRoots.Where(Directory.Exists), targets);
        var enabled = Diagnose.EnabledMods(Root, ver);

        var rows = new List<object>();
        foreach (var t in types)
        {
            var inVanilla = idx.HasType(t);
            var defined = dllRefs.TryGetValue(t, out var dr) ? dr.Where(x => x.EndsWith(" (定义)")).Select(x => x[..^5]).ToList() : new List<string>();
            var referenced = dllRefs.TryGetValue(t, out var rr) ? rr.Where(x => !x.EndsWith(" (定义)")).ToList() : new List<string>();
            var xml = xmlRefs.TryGetValue(t, out var xr) ? xr : new List<string>();

            string verdict;
            if (inVanilla)
                verdict = "原版索引里有这个类型，报错更可能来自加载顺序，或该类型被别的模组重写了";
            else if (defined.Count > 0)
            {
                var off = defined.Where(d => !enabled.Contains(d)).ToList();
                verdict = off.Count > 0
                    ? "定义它的模组没启用：" + string.Join("、", off)
                    : "定义它的模组已启用，但仍加载失败，看该模组自身是否编译失败";
            }
            else if (referenced.Count > 0 || xml.Count > 0)
                verdict = "没有任何已装模组定义它，引用它的模组是主要嫌疑（多半缺前置）";
            else
                verdict = "已装模组里没人引用它，可能是可选兼容补丁引用了未安装的模组，通常可以忽略";

            rows.Add(new
            {
                type = t,
                inVanilla,
                definedBy = defined.Select(x => new { packageId = x, enabled = enabled.Contains(x) }),
                referencedBy = referenced,
                xmlRefs = xml,
                verdict
            });
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            typeCount = types.Count,
            dllsScanned = dlls.Count,
            ms = sw.ElapsedMilliseconds,
            rows
        }, J);
    }

    [McpServerTool, Description("查询目标版本里的类型与成员，用来写补丁时确认 API 到底叫什么、还在不在。给 typeName 返回该类型的全部成员；给 keyword 返回匹配的类型名。")]
    public static string type_info(
        [Description("类型全名，例如 Verse.Pawn 或 RimWorld.ThingDef")] string? typeName = null,
        [Description("类型名关键词，模糊搜索")] string? keyword = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("关键词搜索返回上限，默认 40")] int limit = 40)
    {
        var ver = S(version);
        try
        {
            var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);

            if (!string.IsNullOrWhiteSpace(typeName))
            {
                var found = idx.HasType(typeName!);
                var members = found ? idx.Members(typeName!) : new List<string>();
                return JsonSerializer.Serialize(new
                {
                    ok = found,
                    version = ver,
                    type = typeName,
                    exists = found,
                    memberCount = members.Count,
                    members = members.Take(400)
                }, J);
            }

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var hits = idx.SearchTypes(keyword!, Math.Clamp(limit, 1, 200));
                return JsonSerializer.Serialize(new { ok = hits.Count > 0, version = ver, keyword, count = hits.Count, types = hits }, J);
            }

            return Err("missing_query", "需要 typeName 或 keyword 之一");
        }
        catch (Exception ex)
        {
            return Err("type_info_failed", ex.Message);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "\n…（已截断）";
}





