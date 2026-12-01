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
            : new { path, exists = Directory.Exists(path) };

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

    [McpServerTool, Description("编译一个模组工程。若工程根有 build.ps1 就沿用项目自己的构建脚本（保留其安装逻辑）；否则用 csc 直编到 _State\\build\\out_<时间戳>\\，引用按版本自动选（1.7 用根目录 Assembly-CSharp + UnityStubs + .NET Core 运行时，1.6 用 Managed 下的 mscorlib/UnityEngine）。可顺带跑 api_check。")]
    public static string build_mod(
        [Description("工程目录（模组根，或其下 Source 目录）")] string projectPath,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("编译后立即做 API 静态检查，默认 true")] bool checkApi = true)
    {
        var ver = S(version);
        try
        {
            var res = ModBuilder.Build(Root, ver, projectPath);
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
                ["stdout"] = Truncate(res.StdOut, 4000),
                ["stderr"] = Truncate(res.StdErr, 2000)
            };

            if (res.ExitCode != 0)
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
                    dll = Directory.EnumerateFiles(asmDir, "*.dll").OrderByDescending(f => new FileInfo(f).LastWriteTimeUtc).FirstOrDefault();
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
            var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);

            var issues = new List<ApiIssue>();
            issues.AddRange(ModChecks.CheckXml(modDir, idx, ModTypeIndex.Build(Root, ver)));
            issues.AddRange(ModChecks.CheckSource(modDir, idx));

            var dllsChecked = 0;
            if (includeDll)
            {
                foreach (var dll in Directory.EnumerateFiles(modDir, "*.dll", SearchOption.AllDirectories).Take(40))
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
            var errors = issues.Count(i => i.Severity == "error");

            return JsonSerializer.Serialize(new
            {
                ok = errors == 0,
                version = ver,
                mod = modDir,
                dllsChecked,
                issueCount = issues.Count,
                errorCount = errors,
                byCode = issues.GroupBy(i => i.Code).ToDictionary(g => g.Key, g => g.Count()),
                issues = issues.Take(150)
            }, J);
        }
        catch (Exception ex)
        {
            return Err("check_mod_failed", ex.Message);
        }
    }

    [McpServerTool, Description("把编译产物安装进目标的 Assemblies 目录，先备份同名旧 DLL 再覆盖，最后回读元数据确认可加载。必须传 confirm=true 才会真正写盘。")]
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

            return JsonSerializer.Serialize(new
            {
                ok = true,
                installed = dest,
                backup,
                sizeBytes = new FileInfo(dest).Length,
                postInstallMissing = check.Count,
                note = check.Count > 0 ? "装上的 DLL 仍缺类型/成员，进游戏会炸，先回滚" : "DLL 引用在目标版本里全部能解析"
            }, J);
        }
        catch (Exception ex)
        {
            return Err("install_failed", ex.Message);
        }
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


