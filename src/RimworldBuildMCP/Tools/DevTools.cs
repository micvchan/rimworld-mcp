using System.ComponentModel;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ModelContextProtocol.Server;
using RimworldBuildServer.Services;

namespace RimworldBuildServer.Tools;

/// <summary>
/// 开发侧脚手架。生成的是「能直接被本仓 build_mod 编译、被游戏加载」的最小骨架，
/// 不是一套万能模板：多版本目录用 LoadFolders 分流，DLL 放各版本自己的 Assemblies。
/// </summary>
[McpServerToolType]
public static class DevTools
{
    private static readonly JsonSerializerOptions J = new() { WriteIndented = true };
    private static string Root => RimWorldPaths.Root;
    private static string DefVersion => Environment.GetEnvironmentVariable("RIMWORLD_VERSION") ?? "1.7";
    private static string S(string? v) => string.IsNullOrWhiteSpace(v) ? DefVersion : v!;

    private static string Err(string code, string msg, object? extra = null) =>
        JsonSerializer.Serialize(new { ok = false, error = code, message = msg, extra }, J);

    private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    private static string Slug(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant())
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_') sb.Append(c);
        return sb.Length == 0 ? "mod" : sb.ToString();
    }

    private static string Ident(string s)
    {
        var sb = new StringBuilder();
        var up = true;
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(up ? char.ToUpperInvariant(c) : c); up = false; }
            else up = true;
        }
        var v = sb.ToString();
        if (v.Length == 0) v = "Mod";
        if (!char.IsLetter(v[0])) v = "M" + v;
        return v;
    }

    private static string? AssemblyCsharp(string version)
    {
        var flat = Path.Combine(Root, version, "Assembly-CSharp.dll");
        if (File.Exists(flat)) return flat;
        var managed = Path.Combine(Root, version, "RimWorldWin64_Data", "Managed", "Assembly-CSharp.dll");
        return File.Exists(managed) ? managed : null;
    }

    [McpServerTool, Description("生成一个新模组的最小可用骨架：About/About.xml（含 packageId 校验）、多版本 LoadFolders.xml、各版本的 Defs/Patches/Languages/Assemblies 目录、Source 下的 Harmony 启动类、.gitignore、README（写着用 build_mod 编译、install_dll 装到哪个目录）。生成后可以直接 build_mod 编译，不用先手写工程。目标目录已存在时默认拒绝，避免覆盖正在写的模组。")]
    public static string scaffold_mod(
        [Description("模组显示名，同时用作目录名，例如 \"My Tweaks\"")] string name,
        [Description("packageId，小写、带作者前缀，例如 micvchan.mytweaks。不填则用作者 + 名字自动拼")] string? packageId = null,
        [Description("作者名，默认 micvchan")] string? author = null,
        [Description("支持的版本，逗号分隔，默认取 RIMWORLD_VERSION 或 1.7，例如 \"1.6,1.7\"")] string? versions = null,
        [Description("放在哪个父目录下，默认 <root>\\ModsDev")] string? parentDir = null,
        [Description("About.xml 里的描述，默认一句占位说明")] string? description = null,
        [Description("是否生成 Harmony 启动类（需要 0Harmony.dll，找不到时会说明），默认 true")] bool withHarmony = true,
        [Description("目标目录已存在时是否仍然写入，默认 false")] bool force = false)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Err("name_required", "name 不能为空。");

        name = name.Trim();
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return Err("invalid_name", $"目录名里不能有这些字符：{name}");

        var verList = (string.IsNullOrWhiteSpace(versions) ? DefVersion : versions!)
            .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(v => v.Trim())
            .Distinct()
            .ToList();
        foreach (var v in verList)
            if (!Regex.IsMatch(v, @"^1\.\d+$"))
                return Err("invalid_version", $"版本只能写成 1.6 / 1.7 这种形式，收到：{v}");

        var auth = string.IsNullOrWhiteSpace(author) ? "micvchan" : author!.Trim();
        var pkg = string.IsNullOrWhiteSpace(packageId) ? $"{Slug(auth)}.{Slug(name)}" : packageId!.Trim();
        if (!Regex.IsMatch(pkg, @"^[a-z0-9_]+(\.[a-z0-9_]+)+$"))
            return Err("invalid_package_id",
                $"packageId 必须全小写、至少包含一个点、只能用 a-z 0-9 _，例如 micvchan.mytweaks。收到：{pkg}");

        var parent = string.IsNullOrWhiteSpace(parentDir) ? Path.Combine(Root, "ModsDev") : parentDir!;
        var modDir = Path.Combine(parent, name);
        if (Directory.Exists(modDir) && Directory.EnumerateFileSystemEntries(modDir).Any() && !force)
            return Err("target_exists",
                "目标目录已存在且不是空的，拒绝覆盖（可能是你正在写的模组）。确实要往里补文件再传 force:true。",
                new { modDir });

        var asm = Ident(name);
        var ns = asm;
        var harmony = ModBuilder.FindHarmony(Root, verList[0]);
        var refAssembly = AssemblyCsharp(verList[0]);
        var created = new List<string>();

        void Write(string relative, string content)
        {
            var full = Path.Combine(modDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, new UTF8Encoding(false));
            created.Add(full);
        }

        void MkDir(string relative)
        {
            var full = Path.Combine(modDir, relative);
            Directory.CreateDirectory(full);
        }

        var multi = verList.Count > 1;

        // ---- About ----
        var desc = string.IsNullOrWhiteSpace(description)
            ? "初始骨架，由 rimworld-build 的 scaffold_mod 生成。\nStarter skeleton generated by scaffold_mod."
            : description!.Trim();

        var about = new StringBuilder();
        about.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        about.AppendLine("<ModMetaData>");
        about.AppendLine($"  <name>{Esc(name)}</name>");
        about.AppendLine($"  <author>{Esc(auth)}</author>");
        about.AppendLine($"  <packageId>{pkg}</packageId>");
        about.AppendLine("  <supportedVersions>");
        foreach (var v in verList) about.AppendLine($"    <li>{v}</li>");
        about.AppendLine("  </supportedVersions>");
        about.AppendLine("  <modVersion>0.1.0</modVersion>");
        about.AppendLine($"  <description>{Esc(desc)}</description>");
        if (withHarmony)
        {
            about.AppendLine("  <loadAfter>");
            about.AppendLine("    <li>brrainz.harmony</li>");
            about.AppendLine("  </loadAfter>");
        }
        about.AppendLine("</ModMetaData>");
        Write(Path.Combine("About", "About.xml"), about.ToString());

        // ---- 内容目录 ----
        var contentRoots = multi ? verList.ToList() : new List<string> { "" };
        foreach (var cr in contentRoots)
            foreach (var sub in new[] { "Defs", "Patches", Path.Combine("Languages", "English", "Keyed"), "Assemblies" })
                MkDir(string.IsNullOrEmpty(cr) ? sub : Path.Combine(cr, sub));

        // 空目录进不了 git，也不好确认结构；放一个无害的占位说明
        foreach (var cr in contentRoots)
            Write(string.IsNullOrEmpty(cr) ? "Defs/.keep" : Path.Combine(cr, "Defs", ".keep"),
                "放 *.xml 定义文件；本文件只是占位，游戏不会读它。\nDrop Def XML here; this file is a placeholder, RimWorld ignores it.\n");

        if (multi)
        {
            var lf = new StringBuilder();
            lf.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            lf.AppendLine("<loadFolders>");
            foreach (var v in verList)
            {
                lf.AppendLine($"  <v{v}>");
                lf.AppendLine($"    <li>{v}/</li>");
                lf.AppendLine($"  </v{v}>");
            }
            lf.AppendLine("</loadFolders>");
            Write("LoadFolders.xml", lf.ToString());
        }

        // ---- Source ----
        var src = new StringBuilder();
        if (withHarmony)
        {
            src.AppendLine("using System.Reflection;");
            src.AppendLine("using HarmonyLib;");
        }
        src.AppendLine("using Verse;");
        src.AppendLine();
        src.AppendLine($"namespace {ns};");
        src.AppendLine();
        src.AppendLine("[StaticConstructorOnStartup]");
        src.AppendLine($"public static class Bootstrap");
        src.AppendLine("{");
        src.AppendLine($"    public const string PackageId = \"{pkg}\";");
        src.AppendLine();
        src.AppendLine("    static Bootstrap()");
        src.AppendLine("    {");
        if (withHarmony)
        {
            // PatchAll() 在新版 Harmony 上已过时：靠反射猜程序集在方法内联后会漏补丁，显式传程序集才不会踩
            src.AppendLine("        new Harmony(PackageId).PatchAll(Assembly.GetExecutingAssembly());");
            src.AppendLine($"        Log.Message(\"[{Esc(name)}] patched \" + PackageId);");
        }
        else
        {
            src.AppendLine($"        Log.Message(\"[{Esc(name)}] loaded \" + PackageId);");
        }
        src.AppendLine("    }");
        src.AppendLine("}");
        Write(Path.Combine("Source", asm + ".cs"), src.ToString());

        // ---- .gitignore ----
        Write(".gitignore",
            "# build output\nbin/\nobj/\n*.user\n\n# 编译产物由 install_dll 落到各版本 Assemblies，不入库\nAssemblies/*.dll\n[0-9].[0-9]/Assemblies/*.dll\n");

        // ---- README ----
        var readme = new StringBuilder();
        readme.AppendLine($"# {name}");
        readme.AppendLine();
        readme.AppendLine($"`{pkg}` · 支持 {string.Join(" / ", verList)} · 由 scaffold_mod 生成的骨架。");
        readme.AppendLine();
        readme.AppendLine("## 编译");
        readme.AppendLine();
        readme.AppendLine("```text");
        readme.AppendLine($"build_mod(projectPath: \"{modDir}\", version: \"{verList[^1]}\")");
        readme.AppendLine("```");
        readme.AppendLine();
        readme.AppendLine("编译走 csc 直编，只吃 `Source/**/*.cs`；输出在 `<root>\\_State\\build\\out_<时间戳>\\`，不会写进模组目录。");
        readme.AppendLine();
        readme.AppendLine("## 装进游戏");
        readme.AppendLine();
        var installTarget = multi ? Path.Combine(modDir, verList[^1]) : modDir;
        readme.AppendLine("```text");
        readme.AppendLine($"install_dll(dllPath: \"<out 里的 dll>\", targetModDir: \"{installTarget}\", confirm: true)");
        readme.AppendLine("```");
        readme.AppendLine();
        readme.AppendLine(multi
            ? "LoadFolders.xml 会把各版本分开加载，所以 DLL 要装到对应版本的 `Assemblies/`，不是模组根目录。"
            : "单版本模组的 `Assemblies/` 在模组根目录下。");
        readme.AppendLine();
        readme.AppendLine("## 参考程序集");
        readme.AppendLine();
        readme.AppendLine("| 版本 | Assembly-CSharp.dll | 0Harmony.dll |");
        readme.AppendLine("| --- | --- | --- |");
        foreach (var v in verList)
            readme.AppendLine($"| {v} | `{AssemblyCsharp(v) ?? "未找到"}` | `{ModBuilder.FindHarmony(Root, v) ?? "未找到"}` |");
        readme.AppendLine();
        readme.AppendLine("## 验证");
        readme.AppendLine();
        readme.AppendLine("```text");
        readme.AppendLine("smoke_test(confirm: true)      # 起游戏、看这段日志有没有新增异常");
        readme.AppendLine("game_stop(confirm: true)       # 收尾");
        readme.AppendLine("```");
        readme.AppendLine();
        readme.AppendLine("界面上的载入存档、进殖民地这类点击不在工具能力内，需要人工或桌面自动化补。");
        Write("README.md", readme.ToString());

        return JsonSerializer.Serialize(new
        {
            ok = true,
            modDir,
            packageId = pkg,
            name,
            author = auth,
            versions = verList,
            layout = multi ? "LoadFolders 按版本分流" : "单版本，内容在模组根目录",
            assemblyName = asm,
            harmonyFound = harmony != null,
            harmonyPath = harmony,
            assemblyCSharp = refAssembly,
            files = created,
            nextSteps = new[]
            {
                $"build_mod(projectPath: \"{modDir}\", version: \"{verList[^1]}\")",
                $"install_dll(dllPath: \"<上一步的 outputDll>\", targetModDir: \"{installTarget}\", confirm: true)",
                multi ? "把这个模组目录放进 Mods 或 ModsDev，确认 ModsConfig 里启用后再排序" : "确认 ModsConfig 里启用后再排序",
                "smoke_test(confirm: true) 做一次冒烟，再用 game_stop 收尾"
            },
            warnings = new List<string>
            {
                withHarmony && harmony == null
                    ? "没找到 0Harmony.dll：骨架里仍然写了 HarmonyLib 的 using，编译会失败。装好 Harmony 或改用 withHarmony:false 重生成。"
                    : "",
                refAssembly == null
                    ? $"在 {Path.Combine(Root, verList[0])} 里没找到 Assembly-CSharp.dll，检查 RIMWORLD_ROOT / 版本目录。"
                    : ""
            }.Where(w => w.Length > 0).ToList()
        }, J);
    }

    // ------------------------------------------------------------------
    // 以下四个工具是「改代码 → 编译 → 装机 → 看日志」这条链上的手脚。
    // 共同约定：只碰传进来的工程目录，路径都从模组根算起，
    // 目录不存在就报错而不是顺手创建一份新的模组。
    // ------------------------------------------------------------------

    private static string ContentDir(string modDir, string version)
    {
        var v = Path.Combine(modDir, version);
        return Directory.Exists(v) ? v : modDir;
    }

    private static string PrimaryNamespace(string modDir)
    {
        var src = Path.Combine(modDir, "Source");
        if (Directory.Exists(src))
        {
            foreach (var f in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Take(40))
            {
                var m = Regex.Match(File.ReadAllText(f), @"^\s*namespace\s+([A-Za-z0-9_.]+)", RegexOptions.Multiline);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        return Ident(Path.GetFileName(modDir.TrimEnd('\\', '/')));
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\n…（已截断）";

    private static string? WriteText(string full, string content, bool overwrite)
    {
        if (File.Exists(full) && !overwrite) return null;
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
        return full;
    }

    private static (bool Ok, string? File, List<ApiIssue> Issues, string? Error) BuildAndCheck(
        string modRoot, string ver, IEnumerable<string>? extraRefs)
    {
        BuildResult res;
        try { res = ModBuilder.Build(Root, ver, modRoot, extraRefs); }
        catch (Exception ex) { return (false, null, new List<ApiIssue>(), ex.Message); }

        if (res.Method.StartsWith("refused", StringComparison.Ordinal))
            return (false, null, new List<ApiIssue>(), res.Note);

        if (res.ExitCode != 0)
        {
            var head = string.Join("\n", res.StdOut.Split('\n').Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"\berror CS\d{4}")).Take(8));
            return (false, res.OutputDll, new List<ApiIssue>(), head.Length > 0 ? head : "编译失败，看 stdout");
        }

        var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);
        var issues = ModChecks.Dedup(
            ApiChecker.Check(res.OutputDll, idx, ver)
                .Concat(ModChecks.CheckHarmonyTargets(res.OutputDll, idx)).ToList());
        return (true, res.OutputDll, issues, null);
    }

    [McpServerTool, Description("一键开发循环：编译 → 装进对应版本的 Assemblies（旧 DLL 自动备份）→ 装完再跑一次整包体检 · check_mod → 可选启动一次冒烟。把 build_mod / install_dll / check_mod / smoke_test 合成一次调用，并给出每步的结论。多工程布局要传 projectFile：目录下有不止一个 csproj 又没指定时直接拒绝编译，不去猜——错产物能装进游戏、跑起来也不报错，比编译失败难发现得多。装完把这只 DLL 的旧备份收到最近 3 个。不传 confirm 只回计划、不写盘；编译失败就停在编译，不会把在跑的模组写坏。")]
    public static string dev_cycle(
        [Description("工程目录（模组根，或其下 Source），也可以直接传 .csproj 路径")] string projectPath,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("指定 .csproj（绝对路径）。多工程布局（例如游戏程序集 + CLI + 共享库）必须传：目录下不止一个 csproj 又没指定时，编译会被拒绝而不是猜一个")] string? projectFile = null,
        [Description("编译成功后是否装机，默认 true")] bool install = true,
        [Description("目标模组目录；留空则用工程目录（多版本时自动落到该版本子目录）")] string? targetModDir = null,
        [Description("装机后的文件名（不含扩展名），留空沿用 DLL 文件名")] string? renameTo = null,
        [Description("装完是否启动游戏做冒烟，默认 false（启动会占终端几十秒，且要求当前没有实例在跑）")] bool launch = false,
        [Description("冒烟观察秒数，默认 90")] int waitSeconds = 90,
        [Description("额外引用程序集，分号分隔")] string? extraRefs = null,
        [Description("必须为 true 才真正编译/覆盖 DLL/启动游戏")] bool confirm = false)
    {
        var ver = S(version);
        var modRoot = ModBuilder.FindModRoot(projectPath) ?? projectPath;
        if (!Directory.Exists(modRoot))
            return Err("mod_dir_not_found", modRoot);

        var contentDir = ContentDir(modRoot, ver);
        var targetDir = string.IsNullOrWhiteSpace(targetModDir) ? contentDir : targetModDir!;
        var destDir = Path.Combine(targetDir, "Assemblies");

        if (!confirm)
        {
            return JsonSerializer.Serialize(new
            {
                ok = true,
                dryRun = true,
                version = ver,
                modRoot,
                contentDir,
                wouldBuild = new
                {
                    projectPath = modRoot,
                    projectFile = string.IsNullOrWhiteSpace(projectFile)
                        ? (projectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? projectPath : "<未指定：目录下有多个 csproj 会拒绝编译>")
                        : projectFile,
                    extraRefs = extraRefs ?? ""
                },
                wouldInstall = install ? new { destDir, renameTo = renameTo ?? "<沿用 DLL 名>" } : null,
                wouldLaunch = launch ? new { waitSeconds = Math.Clamp(waitSeconds, 5, 900) } : null,
                note = "dryRun 不编译不写盘。要真跑再调一次并传 confirm:true。"
            }, J);
        }

        var extra = string.IsNullOrWhiteSpace(extraRefs)
            ? null
            : extraRefs!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        // projectPath 直接给 .csproj 时视为 projectFile，和 build_mod 一个口径
        var csproj = projectFile;
        if (string.IsNullOrWhiteSpace(csproj) && projectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            csproj = projectPath;

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["version"] = ver,
            ["modRoot"] = modRoot
        };

        BuildResult res;
        try { res = ModBuilder.Build(Root, ver, modRoot, extra, false, false, csproj); }
        catch (Exception ex) { return Err("build_failed", ex.Message, new { modRoot }); }

        payload["build"] = new
        {
            ok = res.ExitCode == 0,
            errors = res.Errors,
            warnings = res.Warnings,
            outputDll = res.OutputDll,
            method = res.Method,
            durationMs = res.DurationMs,
            // 工程定义 / 目录直编 / 拒绝编译，是三种不同的产物来源，不能混在一个 ok 里
            projectFile = res.ProjectFile,
            assemblyName = res.AssemblyName,
            sourceCount = res.Sources.Count,
            buildWarnings = res.Warnings_.Take(30),
            note = res.Note,
            stdout = Truncate(res.StdOut, 2500)
        };

        if (res.Method.StartsWith("refused", StringComparison.Ordinal))
        {
            payload["stage"] = "build";
            payload["hint"] = "没编也没装：目录里有多个 csproj 又没指定工程，拒绝猜。把要编的那个 .csproj 传给 projectFile 再调一次。";
            return JsonSerializer.Serialize(payload, J);
        }

        if (res.ExitCode != 0)
        {
            payload["stage"] = "build";
            payload["hint"] = "编译没过，什么都没装。先按 stdout 里的 CS 错误改源码。";
            return JsonSerializer.Serialize(payload, J);
        }

        payload["ok"] = true;
        payload["stage"] = install ? "install" : "build";

        if (install)
        {
            if (string.IsNullOrEmpty(res.OutputDll) || !File.Exists(res.OutputDll))
            {
                payload["ok"] = false;
                payload["hint"] = "编译成功但没有产物路径，检查工程是否真的产出 DLL。";
                return JsonSerializer.Serialize(payload, J);
            }

            Directory.CreateDirectory(destDir);
            var name = string.IsNullOrWhiteSpace(renameTo) ? Path.GetFileNameWithoutExtension(res.OutputDll) : renameTo!;
            var dest = Path.Combine(destDir, name + ".dll");
            string? backup = null;
            if (File.Exists(dest))
            {
                backup = dest + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                File.Copy(dest, backup, true);
            }
            File.Copy(res.OutputDll, dest, true);

            var check = ApiChecker.Check(dest, RefIndex.Build(Root, Path.Combine(Root, ver), ver), ver);
            // 装进去的是谁的 DLL：文件名与元数据里的 AssemblyName 对一眼，错产物至少留个痕迹
            var asmName = ModBuilder.ReadAssemblyName(dest);
            // 每装一次留一个 .bak_，不收就堆成山
            var prune = BackupPruner.Prune(dest);
            var installPayload = new Dictionary<string, object?>
            {
                ["installed"] = dest,
                ["backup"] = backup,
                ["sizeBytes"] = new FileInfo(dest).Length,
                ["assemblyName"] = asmName,
                ["packageId"] = BuildTools.AboutPackageId(targetDir),
                ["missing"] = check.Count,
                ["prunedBackups"] = prune.Removed,
                ["keptBackups"] = prune.KeptNames,
                ["note"] = check.Count > 0 ? "装上的 DLL 仍有缺类型/成员，进游戏会炸" : "引用全部能解析"
            };
            if (asmName != null && !string.Equals(asmName, Path.GetFileNameWithoutExtension(dest), StringComparison.OrdinalIgnoreCase))
                installPayload["warning"] = "assembly-name-mismatch: 文件叫 " + Path.GetFileName(dest) + "，里面的 AssemblyName 是 " + asmName
                    + "。确认装的是这个模组该有的产物；多工程布局下常见于误用了目录直编。";
            if (prune.Warning != null) installPayload["pruneWarning"] = prune.Warning;
            payload["install"] = installPayload;
            if (check.Count > 0)
            {
                payload["ok"] = false;
                payload["hint"] = backup != null ? $"回滚：把 {backup} 复制回 {dest}" : "这次没有旧 DLL 可回滚，先修 API 再重装。";
            }

            // 装完直接体检一遍：XML Class 名 / 源码反射 / Harmony 目标 / DLL 引用，省掉再单独调 check_mod
            var health = BuildTools.ModHealth(destDir, ver, true);
            payload["checkMod"] = new
            {
                ok = health.ErrorCount == 0,
                dllsChecked = health.DllsChecked,
                issueCount = health.Issues.Count,
                errorCount = health.ErrorCount,
                byCode = health.ByCode,
                issues = health.Issues.Take(12)
            };
            if (health.ErrorCount > 0)
            {
                payload["ok"] = false;
                payload["hint"] = "装上了但整包体检有 error（见 checkMod.issues）：这类进游戏会炸，先按类型/成员名改再装。";
            }
        }

        if (launch && payload["ok"] is true)
        {
            var smoke = GameTools.smoke_test(ver, Math.Clamp(waitSeconds, 5, 900), null, false, true);
            try
            {
                using var doc = JsonDocument.Parse(smoke);
                payload["launch"] = doc.RootElement.Clone();
                var verdict = doc.RootElement.TryGetProperty("verdict", out var v) ? v.GetString() : null;
                payload["stage"] = "launch";
                if (verdict is "fail_fast" or "fail") payload["ok"] = false;
            }
            catch
            {
                payload["launch"] = smoke;
            }
        }

        return JsonSerializer.Serialize(payload, J);
    }

    [McpServerTool, Description("生成一个 Def 的 XML 骨架到对应版本的 Defs 子目录，并顺手写一份 DefInjected 语言条目。支持 ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef。生成的是能加载的最小结构，数值和贴图仍需按设计改。")]
    public static string new_def(
        [Description("工程目录（模组根）")] string projectPath,
        [Description("Def 类型：ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef")] string defType,
        [Description("defName：英文、首字母大写、不带空格，例如 MYFancyIngot")] string defName,
        [Description("显示名；不填就用 defName")] string? label = null,
        [Description("描述；不填就给一句占位")] string? description = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("往 def 里再塞一段原始 XML（可选）")] string? extraXml = null,
        [Description("同名文件已存在时是否覆盖，默认 false")] bool overwrite = false)
    {
        var ver = S(version);
        var modRoot = ModBuilder.FindModRoot(projectPath) ?? projectPath;
        if (!Directory.Exists(modRoot)) return Err("mod_dir_not_found", modRoot);

        defName = (defName ?? "").Trim();
        if (!Regex.IsMatch(defName, @"^[A-Za-z][A-Za-z0-9_]*$"))
            return Err("invalid_def_name", $"defName 只能字母数字下划线且字母开头，收到：{defName}");

        var type = (defType ?? "").Trim() switch
        {
            var t when t.Equals("ThingDef", StringComparison.OrdinalIgnoreCase) => "ThingDef",
            var t when t.Equals("HediffDef", StringComparison.OrdinalIgnoreCase) => "HediffDef",
            var t when t.Equals("RecipeDef", StringComparison.OrdinalIgnoreCase) => "RecipeDef",
            var t when t.Equals("ThoughtDef", StringComparison.OrdinalIgnoreCase) => "ThoughtDef",
            var t when t.Equals("TraitDef", StringComparison.OrdinalIgnoreCase) => "TraitDef",
            var t when t.Equals("IncidentDef", StringComparison.OrdinalIgnoreCase) => "IncidentDef",
            _ => ""
        };
        if (type.Length == 0)
            return Err("unsupported_def_type", "目前只支持 ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef。", new { defType });

        var lbl = string.IsNullOrWhiteSpace(label) ? defName : label!.Trim();
        var desc = string.IsNullOrWhiteSpace(description) ? $"{defName}（由 new_def 生成的占位描述）" : description!.Trim();

        var folder = type switch
        {
            "ThingDef" => "Things",
            "HediffDef" => "Hediffs",
            "RecipeDef" => "Recipes",
            "ThoughtDef" => "Thoughts",
            "TraitDef" => "Traits",
            _ => "Incidents"
        };

        var body = new StringBuilder();
        switch (type)
        {
            case "ThingDef":
                body.AppendLine("  <ThingDef ParentName=\"ResourceBase\">");
                body.AppendLine($"    <defName>{Esc(defName)}</defName>");
                body.AppendLine($"    <label>{Esc(lbl)}</label>");
                body.AppendLine($"    <description>{Esc(desc)}</description>");
                body.AppendLine("    <graphicData>");
                body.AppendLine($"      <texPath>Things/Item/{Esc(defName)}</texPath>");
                body.AppendLine("      <graphicClass>Graphic_Single</graphicClass>");
                body.AppendLine("    </graphicData>");
                body.AppendLine("    <stackLimit>75</stackLimit>");
                body.AppendLine("    <statBases>");
                body.AppendLine("      <MarketValue>1.2</MarketValue>");
                body.AppendLine("      <Mass>0.5</Mass>");
                body.AppendLine("    </statBases>");
                body.AppendLine("    <thingCategories>");
                body.AppendLine("      <li>Resources</li>");
                body.AppendLine("    </thingCategories>");
                body.AppendLine("  </ThingDef>");
                break;
            case "HediffDef":
                body.AppendLine("  <HediffDef>");
                body.AppendLine($"    <defName>{Esc(defName)}</defName>");
                body.AppendLine($"    <label>{Esc(lbl)}</label>");
                body.AppendLine($"    <description>{Esc(desc)}</description>");
                body.AppendLine("    <hediffClass>HediffWithComps</hediffClass>");
                body.AppendLine("    <isBad>true</isBad>");
                body.AppendLine("    <initialSeverity>0.2</initialSeverity>");
                body.AppendLine("    <defaultLabelColor>(1, 0.6, 0.6)</defaultLabelColor>");
                body.AppendLine("    <comps />");
                body.AppendLine("  </HediffDef>");
                break;
            case "RecipeDef":
                body.AppendLine("  <RecipeDef>");
                body.AppendLine($"    <defName>{Esc(defName)}</defName>");
                body.AppendLine($"    <label>{Esc(lbl)}</label>");
                body.AppendLine($"    <description>{Esc(desc)}</description>");
                body.AppendLine("    <jobString>Working.</jobString>");
                body.AppendLine("    <workAmount>1200</workAmount>");
                body.AppendLine("    <ingredients>");
                body.AppendLine("      <li>");
                body.AppendLine("        <filter><thingDefs><li>Steel</li></thingDefs></filter>");
                body.AppendLine("        <count>15</count>");
                body.AppendLine("      </li>");
                body.AppendLine("    </ingredients>");
                body.AppendLine("    <fixedIngredientFilter><thingDefs><li>Steel</li></thingDefs></fixedIngredientFilter>");
                body.AppendLine("    <products>");
                body.AppendLine("      <Steel>1</Steel>");
                body.AppendLine("    </products>");
                body.AppendLine("    <recipeUsers>");
                body.AppendLine("      <li>TableMachining</li>");
                body.AppendLine("    </recipeUsers>");
                body.AppendLine("  </RecipeDef>");
                break;
            case "ThoughtDef":
                body.AppendLine("  <ThoughtDef>");
                body.AppendLine($"    <defName>{Esc(defName)}</defName>");
                body.AppendLine("    <thoughtClass>Thought_Memory</thoughtClass>");
                body.AppendLine("    <durationDays>5</durationDays>");
                body.AppendLine("    <stages>");
                body.AppendLine("      <li>");
                body.AppendLine($"        <label>{Esc(lbl)}</label>");
                body.AppendLine($"        <description>{Esc(desc)}</description>");
                body.AppendLine("        <baseMoodEffect>-4</baseMoodEffect>");
                body.AppendLine("      </li>");
                body.AppendLine("    </stages>");
                body.AppendLine("  </ThoughtDef>");
                break;
            case "TraitDef":
                body.AppendLine("  <TraitDef>");
                body.AppendLine($"    <defName>{Esc(defName)}</defName>");
                body.AppendLine($"    <label>{Esc(lbl)}</label>");
                body.AppendLine($"    <description>{Esc(desc)}</description>");
                body.AppendLine("    <degreeDatas>");
                body.AppendLine("      <li>");
                body.AppendLine($"        <label>{Esc(lbl)}</label>");
                body.AppendLine($"        <description>{Esc(desc)}</description>");
                body.AppendLine("        <skillGains><Shooting>2</Shooting></skillGains>");
                body.AppendLine("      </li>");
                body.AppendLine("    </degreeDatas>");
                body.AppendLine("  </TraitDef>");
                break;
            default:
                body.AppendLine("  <IncidentDef>");
                body.AppendLine($"    <defName>{Esc(defName)}</defName>");
                body.AppendLine($"    <label>{Esc(lbl)}</label>");
                body.AppendLine($"    <description>{Esc(desc)}</description>");
                body.AppendLine("    <category>Misc</category>");
                body.AppendLine("    <workerClass>IncidentWorker_ThingDrop</workerClass>");
                body.AppendLine("    <baseChance>0.2</baseChance>");
                body.AppendLine("    <minRefireDays>5</minRefireDays>");
                body.AppendLine("  </IncidentDef>");
                break;
        }

        var xml = new StringBuilder();
        xml.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        xml.AppendLine("<Defs>");
        xml.Append(body);
        if (!string.IsNullOrWhiteSpace(extraXml))
        {
            xml.AppendLine("  <!-- extraXml -->");
            xml.AppendLine(extraXml!.TrimEnd());
        }
        xml.AppendLine("</Defs>");

        var content = ContentDir(modRoot, ver);
        var defFile = Path.Combine(content, "Defs", folder, defName + ".xml");
        var written = WriteText(defFile, xml.ToString(), overwrite);
        if (written == null)
            return Err("file_exists", "同名 Def 文件已存在，确认要覆盖再传 overwrite:true。", new { defFile });

        var langXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<LanguageData>
  <{defName}.label>{Esc(lbl)}</{defName}.label>
  <{defName}.description>{Esc(desc)}</{defName}.description>
</LanguageData>
""";
        var langFile = Path.Combine(content, "Languages", "English", "DefInjected", type, defName + ".xml");
        WriteText(langFile, langXml, overwrite);

        var warnings = new List<string>();
        if (type == "ThingDef")
            warnings.Add($"贴图缺了会在加载时报错：把 PNG 放到 {Path.Combine(content, "Textures", "Things", "Item", defName + ".png")}");
        if (type == "RecipeDef")
            warnings.Add("<products> 里暂时写的是产出 Steel 1 个，按需要换成你自己的 thingDefName 与数量。");
        if (type == "IncidentDef")
            warnings.Add("workerClass 用的是原版 IncidentWorker_ThingDrop，实际生效通常还要补 parms/thingDef；先确认事件能触发再谈平衡。");

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            defType = type,
            defName,
            defFile = written,
            languageFile = langFile,
            texture = type == "ThingDef" ? Path.Combine(content, "Textures", "Things", "Item", defName + ".png") : null,
            xml = xml.ToString(),
            nextSteps = new[]
            {
                $"改数值后再跑 dev_cycle(projectPath: \"{modRoot}\", confirm: true)",
                "Def 改动不需要重编译：只要 XML 在启用目录里，重启游戏即生效"
            },
            warnings
        }, J);
    }

    [McpServerTool, Description("生成一个 ThingComp：CompXxx 子类 + CompProperties_Xxx，并按需编译验证。同时在 Docs 下留一份 comps 段示例，说明这个 comp 怎么挂到 ThingDef 上。")]
    public static string new_comp(
        [Description("工程目录（模组根）")] string projectPath,
        [Description("组件类名，例如 CompFoo（自动补 Comp 前缀与命名空间）")] string className,
        [Description("命名空间，默认取工程里已有源码的命名空间")] string? ns = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("生成后立即编译并做 API 检查，默认 true")] bool verify = true,
        [Description("同名 .cs 已存在时是否覆盖，默认 false")] bool overwrite = false)
    {
        var ver = S(version);
        var modRoot = ModBuilder.FindModRoot(projectPath) ?? projectPath;
        if (!Directory.Exists(modRoot)) return Err("mod_dir_not_found", modRoot);

        var raw = (className ?? "").Trim();
        if (raw.Length == 0) return Err("name_required", "className 不能为空。");
        var comp = raw.StartsWith("Comp", StringComparison.Ordinal) ? raw : "Comp" + Ident(raw);
        if (!Regex.IsMatch(comp, @"^[A-Za-z][A-Za-z0-9_]*$"))
            return Err("invalid_class_name", $"类名只能用字母数字下划线，收到：{raw}");

        var nameSpace = string.IsNullOrWhiteSpace(ns) ? PrimaryNamespace(modRoot) : ns!.Trim();
        var props = "CompProperties_" + comp.Substring(4);

        var code = new StringBuilder();
        code.AppendLine("using Verse;");
        code.AppendLine();
        code.AppendLine($"namespace {nameSpace};");
        code.AppendLine();
        code.AppendLine("/// <summary>");
        code.AppendLine($"/// 挂在 ThingDef 上的组件。XML 里写 <li Class=\"{nameSpace}.{props}\" />。");
        code.AppendLine("/// </summary>");
        code.AppendLine($"public class {comp} : ThingComp");
        code.AppendLine("{");
        code.AppendLine($"    public {props} Props => ({props})props;");
        code.AppendLine();
        code.AppendLine("    public override void PostExposeData()");
        code.AppendLine("    {");
        code.AppendLine("        base.PostExposeData();");
        code.AppendLine("        // 需要存盘的状态在这里加：Scribe_Values.Look(ref someField, \"someField\", 0f);");
        code.AppendLine("    }");
        code.AppendLine();
        code.AppendLine("    public override string CompInspectStringExtra()");
        code.AppendLine("    {");
        code.AppendLine("        return null;   // 想在详情面板多显示一行就改这里");
        code.AppendLine("    }");
        code.AppendLine("}");
        code.AppendLine();
        code.AppendLine($"public class {props} : CompProperties");
        code.AppendLine("{");
        code.AppendLine("    public float someValue = 1f;");
        code.AppendLine();
        code.AppendLine($"    public {props}() => compClass = typeof({comp});");
        code.AppendLine("}");

        var file = Path.Combine(modRoot, "Source", comp + ".cs");
        var written = WriteText(file, code.ToString(), overwrite);
        if (written == null)
            return Err("file_exists", "同名源码已存在，确认要覆盖再传 overwrite:true。", new { file });

        var snippet = $"""
  <comps>
    <li Class="{nameSpace}.{props}">
      <someValue>1.5</someValue>
    </li>
  </comps>
""";
        var docFile = Path.Combine(modRoot, "Docs", comp + ".md");
        WriteText(docFile,
            $"# {comp}\n\n把下面这段塞进目标 ThingDef（或它的 ParentName 继承链上）：\n\n```xml\n{snippet}```\n\n"
            + "`someValue` 之类的字段名必须和 CompProperties 里的字段一一对应，拼错会在加载期报错。\n", true);

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["version"] = ver,
            ["file"] = written,
            ["class"] = $"{nameSpace}.{comp}",
            ["properties"] = $"{nameSpace}.{props}",
            ["snippet"] = snippet,
            ["doc"] = docFile
        };

        if (verify)
        {
            var (ok, dll, issues, error) = BuildAndCheck(modRoot, ver, null);
            payload["verify"] = new { ok, dll, issueCount = issues.Count, error };
            payload["ok"] = ok && error == null;
            if (!ok && error != null) payload["hint"] = error;
            else if (issues.Count > 0) payload["hint"] = "编译过了但 API 检查有缺失成员，先按 issues 改。";
        }

        return JsonSerializer.Serialize(payload, J);
    }

    [McpServerTool, Description("生成一个 Harmony 补丁类骨架（prefix / postfix / transpiler），用字符串目标，不需要先引用对方的 DLL；生成后默认编译并用 api_check 校验目标类型和方法是否真的存在，名字拼错会当场报出来。")]
    public static string new_patch(
        [Description("工程目录（模组根）")] string projectPath,
        [Description("目标类型的完整名，例如 Verse.Pawn 或 Verse.AI.JobDriver")] string targetType,
        [Description("目标方法名，例如 Tick 或 CurToil 的 getter 写成 get_CurToil")] string method,
        [Description("prefix / postfix / transpiler，默认 postfix")] string kind = "postfix",
        [Description("原方法返回类型，例如 void / bool / int；postfix 想改返回值时才需要")] string? resultType = null,
        [Description("补丁类名，默认 <方法名>Patch")] string? patchName = null,
        [Description("命名空间，默认 <工程命名空间>.Patches")] string? ns = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("生成后立即编译并校验目标，默认 true")] bool verify = true,
        [Description("同名 .cs 已存在时是否覆盖，默认 false")] bool overwrite = false)
    {
        var ver = S(version);
        var modRoot = ModBuilder.FindModRoot(projectPath) ?? projectPath;
        if (!Directory.Exists(modRoot)) return Err("mod_dir_not_found", modRoot);

        targetType = (targetType ?? "").Trim();
        method = (method ?? "").Trim();
        if (!Regex.IsMatch(targetType, @"^[A-Za-z_][A-Za-z0-9_.]*$"))
            return Err("invalid_target_type", $"targetType 要写完整类型名，例如 Verse.Pawn。收到：{targetType}");
        if (!Regex.IsMatch(method, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            return Err("invalid_method", $"method 只能写方法名。收到：{method}");

        var k = (kind ?? "postfix").Trim().ToLowerInvariant();
        if (k is not ("prefix" or "postfix" or "transpiler"))
            return Err("invalid_kind", "kind 只能是 prefix / postfix / transpiler。", new { kind });

        var nameSpace = string.IsNullOrWhiteSpace(ns) ? PrimaryNamespace(modRoot) + ".Patches" : ns!.Trim();
        var cls = string.IsNullOrWhiteSpace(patchName) ? method.TrimStart('g', 'e', 't', '_') + "Patch" : patchName!.Trim();
        cls = Ident(cls);
        if (!cls.EndsWith("Patch", StringComparison.Ordinal)) cls += "Patch";

        var code = new StringBuilder();
        if (k == "transpiler")
        {
            code.AppendLine("using System.Collections.Generic;");
            code.AppendLine("using System.Reflection.Emit;");
            code.AppendLine("using HarmonyLib;");
        }
        else
        {
            code.AppendLine("using HarmonyLib;");
        }
        code.AppendLine("using Verse;");
        code.AppendLine();
        code.AppendLine($"namespace {nameSpace};");
        code.AppendLine();
        code.AppendLine($"/// <summary>{targetType}.{method} 的 {k} 补丁。</summary>");
        code.AppendLine($"[HarmonyPatch(\"{targetType}\", \"{method}\")]");
        code.AppendLine($"public static class {cls}");
        code.AppendLine("{");
        if (k == "prefix")
        {
            code.AppendLine("    // 返回 false 会跳过原方法。要看原方法的参数就补同名参数（pawn、__instance 等）。");
            code.AppendLine("    // __instance 现在是 object：补丁还没引用目标程序集时只能这样写，加 extraRefs 后可换成强类型。");
            code.AppendLine("    public static bool Prefix(object __instance)");
            code.AppendLine("    {");
            code.AppendLine("        return true;");
            code.AppendLine("    }");
        }
        else if (k == "postfix")
        {
            var rt = string.IsNullOrWhiteSpace(resultType) ? "void" : resultType!.Trim();
            code.AppendLine("    // __instance 现在是 object：补丁还没引用目标程序集时只能这样写，加 extraRefs 后可换成强类型。");
            if (rt == "void")
            {
                code.AppendLine("    public static void Postfix(object __instance)");
            }
            else
            {
                code.AppendLine($"    public static void Postfix(object __instance, ref {rt} __result)");
            }
            code.AppendLine("    {");
            code.AppendLine("    }");
        }
        else
        {
            code.AppendLine("    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)");
            code.AppendLine("    {");
            code.AppendLine("        foreach (var ins in instructions)");
            code.AppendLine("        {");
            code.AppendLine("            // 在这里匹配目标指令，例如 OpCodes.Call + 方法名");
            code.AppendLine("            yield return ins;");
            code.AppendLine("        }");
            code.AppendLine("    }");
        }
        code.AppendLine("}");

        var file = Path.Combine(modRoot, "Source", "Patches", cls + ".cs");
        var written = WriteText(file, code.ToString(), overwrite);
        if (written == null)
            return Err("file_exists", "同名补丁文件已存在，确认要覆盖再传 overwrite:true。", new { file });

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["version"] = ver,
            ["file"] = written,
            ["patchClass"] = $"{nameSpace}.{cls}",
            ["target"] = $"{targetType}.{method}",
            ["kind"] = k,
            ["note"] = "Bootstrap 里已是 PatchAll(Assembly.GetExecutingAssembly())，新补丁类不用再手工注册。"
        };

        if (verify)
        {
            var (ok, dll, issues, error) = BuildAndCheck(modRoot, ver, null);
            var targetIssues = issues.Where(i => i.Code.Contains("harmony", StringComparison.OrdinalIgnoreCase)).ToList();
            payload["verify"] = new
            {
                ok,
                dll,
                issueCount = issues.Count,
                targetFound = targetIssues.Count == 0,
                targetIssues = targetIssues.Take(5),
                error
            };
            payload["ok"] = ok && error == null && targetIssues.Count == 0;
            if (targetIssues.Count > 0)
                payload["hint"] = "目标类型/方法没对上：api_check 找不到这个成员，补丁进游戏会打不上。先按 targetIssues 里的类型名核对。";
            else if (!ok && error != null) payload["hint"] = error;
        }

        return JsonSerializer.Serialize(payload, J);
    }

    // ------------------------------------------------------------------
    // XML 补丁：大多数兼容性修正其实不需要 C#，只要一条 PatchOperation。
    // 这里负责把 xpath 拼对、把文件放进 Patches/，并顺手粗扫目标 def 在不在本机。
    // ------------------------------------------------------------------

    [McpServerTool, Description("生成一个 XML PatchOperation 补丁（add / replace / insert / remove / setname），不用写 C#、不用重新编译。自动拼出指向目标 Def 的 xpath，可选 ifMod 把它包成「这个模组在场才生效」的条件补丁；同时在本机 Defs 里粗扫目标 defName 是否存在（3 秒预算，扫不完会如实说超时，不假装没找到）。")]
    public static string new_xml_patch(
        [Description("工程目录（模组根）")] string projectPath,
        [Description("要改的 Def 的 defName，例如 Steel 或 MYFancyIngot")] string targetDef,
        [Description("操作：add / replace / insert / remove / setname")] string operation,
        [Description("Def 类型（拼 xpath 用）：ThingDef / HediffDef / RecipeDef / ResearchProjectDef 等，默认 ThingDef")] string? targetType = null,
        [Description("要改的字段路径，相对 Def 节点，例如 statBases 或 comps 或 statBases/MarketValue")] string? field = null,
        [Description("要写入的 XML 片段（add / replace / insert 用）；setname 时填新名字")] string? value = null,
        [Description("完全手写 xpath（给了就不按 targetDef/field 拼）")] string? xpath = null,
        [Description("insert 时的位置：Append（默认）或 Prepend")] string? insertPosition = null,
        [Description("条件补丁：只有这个 packageId 的模组在场时才打，例如 brrainz.harmony")] string? ifMod = null,
        [Description("补丁文件名（不含扩展名），默认 Patch_<目标Def>_<字段>")] string? patchName = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("同名文件已存在时是否覆盖，默认 false")] bool overwrite = false)
    {
        var ver = S(version);
        var modRoot = ModBuilder.FindModRoot(projectPath) ?? projectPath;
        if (!Directory.Exists(modRoot)) return Err("mod_dir_not_found", modRoot);

        targetDef = (targetDef ?? "").Trim();
        var type = string.IsNullOrWhiteSpace(targetType) ? "ThingDef" : targetType!.Trim();
        var op = (operation ?? "").Trim().ToLowerInvariant();

        var opClass = op switch
        {
            "add" => "PatchOperationAdd",
            "replace" => "PatchOperationReplace",
            "insert" => "PatchOperationInsert",
            "remove" => "PatchOperationRemove",
            "setname" => "PatchOperationSetName",
            _ => ""
        };
        if (opClass.Length == 0)
            return Err("unsupported_operation", "操作只支持 add / replace / insert / remove / setname。", new { operation });

        var fieldPath = (field ?? "").Trim().Trim('/');
        var xp = (xpath ?? "").Trim();
        if (xp.Length == 0)
        {
            if (targetDef.Length == 0)
                return Err("missing_target", "要么给 targetDef + field，要么直接给 xpath。");
            if (op == "setname")
            {
                // setname 自己就是改 defName，字段路径没有意义
                xp = $"Defs/{type}[defName=\"{Esc(targetDef)}\"]";
            }
            else
            {
                if (fieldPath.Length == 0)
                    return Err("missing_field", $"{op} 需要 field（例如 statBases 或 comps）。也可以直接给 xpath。");
                xp = $"Defs/{type}[defName=\"{Esc(targetDef)}\"]/{string.Join("/", fieldPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Esc))}";
            }
        }

        if (op is "add" or "replace" or "insert" && string.IsNullOrWhiteSpace(value))
            return Err("missing_value", $"{op} 需要 value（一段 XML）。");
        if (op == "setname" && string.IsNullOrWhiteSpace(value))
            return Err("missing_value", "setname 需要 value（新的 defName）。");

        var inner = new StringBuilder();
        inner.AppendLine($"    <Operation Class=\"{opClass}\">");
        inner.AppendLine($"      <xpath>{Esc(xp)}</xpath>");
        var repaired = false;
        if (op == "setname")
        {
            inner.AppendLine($"      <name>{Esc(value!.Trim())}</name>");
        }
        else if (op != "remove")
        {
            var frag = NormalizeFragment(value!);
            if (frag == null)
                return Err("invalid_value_xml", "value 必须是合法的 XML 片段（例如 <Mass>0.8</Mass> 或 <li>Foo</li>）；闭合标签漏了也补不回来。", new { value });
            repaired = !string.Equals(frag, value!.Trim(), StringComparison.Ordinal);
            inner.AppendLine("      <value>");
            foreach (var line in frag.Replace("\r\n", "\n").Split('\n'))
                inner.AppendLine("        " + line);
            inner.AppendLine("      </value>");
        }
        if (op == "insert")
        {
            var order = string.Equals(insertPosition, "Prepend", StringComparison.OrdinalIgnoreCase) ? "Prepend" : "Append";
            inner.AppendLine($"      <order>{order}</order>");
        }
        inner.AppendLine("    </Operation>");

        string body;
        if (!string.IsNullOrWhiteSpace(ifMod))
        {
            // 经典条件补丁：模组不在场就整段跳过，而不是打一半报错
            body = $"<Patch>\n  <Operation Class=\"PatchOperationFindMod\">\n    <mods>\n      <li>{Esc(ifMod!.Trim())}</li>\n    </mods>\n    <match Class=\"PatchOperationSequence\">\n      <operations>\n{inner}      </operations>\n    </match>\n  </Operation>\n</Patch>\n";
        }
        else
        {
            body = $"<Patch>\n{inner}</Patch>\n";
        }

        var name = string.IsNullOrWhiteSpace(patchName)
            ? "Patch_" + Slug(string.Join("_", new[] { targetDef, fieldPath }.Where(s => !string.IsNullOrEmpty(s))) + (op == "remove" ? "_Remove" : ""))
            : patchName!.Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9_\-]+$"))
            return Err("invalid_patch_name", "补丁文件名只能字母数字下划线短横线。", new { patchName = name });

        var content = ContentDir(modRoot, ver);
        var file = Path.Combine(content, "Patches", name + ".xml");
        var written = WriteText(file, body, overwrite);
        if (written == null)
            return Err("file_exists", "同名补丁已存在，确认要覆盖再传 overwrite:true。", new { file });

        // 粗扫目标 def：只读路径里带 \Defs\ 的 xml，3 秒预算，扫不完就报超时
        object scan;
        if (targetDef.Length == 0)
        {
            scan = new { skipped = true, reason = "没有 targetDef（用了手写 xpath）" };
        }
        else
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var roots = new List<string> { Path.Combine(Root, ver, "Data"), Path.Combine(Root, ver, "Mods") };
            var needle = $"<defName>{targetDef}</defName>";
            var hits = new List<string>();
            var scanned = 0;
            var timedOut = false;

            foreach (var r in roots.Where(Directory.Exists))
            {
                foreach (var f in Directory.EnumerateFiles(r, "*.xml", SearchOption.AllDirectories))
                {
                    if (sw.ElapsedMilliseconds > 3000) { timedOut = true; break; }
                    if (!f.Contains(@"\Defs\", StringComparison.OrdinalIgnoreCase) &&
                        !f.Contains("/Defs/", StringComparison.OrdinalIgnoreCase)) continue;
                    var fi = new FileInfo(f);
                    if (fi.Length > 8 * 1024 * 1024) continue;
                    scanned++;
                    try
                    {
                        var text = File.ReadAllText(f);
                        var i = text.IndexOf(needle, StringComparison.Ordinal);
                        if (i < 0) i = text.IndexOf($"<defName>{targetDef}</defName>".Replace(" ", ""), StringComparison.Ordinal);
                        if (i >= 0) { hits.Add(f); if (hits.Count >= 3) break; }
                    }
                    catch { /* 读不了就跳过，不因为一个坏文件中断 */ }
                }
                if (timedOut || hits.Count >= 3) break;
            }

            scan = new
            {
                found = hits.Count > 0,
                timedOut,
                scannedFiles = scanned,
                elapsedMs = sw.ElapsedMilliseconds,
                hits,
                note = hits.Count == 0 && !timedOut
                    ? "本机 1.x/Data 与 1.x/Mods 下没找到这个 defName：可能拼错，或它来自工坊订阅（那里没扫）。"
                    : (timedOut ? "扫描超时，没扫完 —— 找不到不等于不存在。" : null)
            };
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            file = written,
            operation = opClass,
            xpath = xp,
            ifMod = string.IsNullOrWhiteSpace(ifMod) ? null : ifMod!.Trim(),
            target = targetDef,
            valueRepaired = repaired,
            targetScan = scan,
            note = repaired
                ? "value 少了闭合标签，已按开标签自动补上；建议回头看一眼写入的 XML。"
                : (op == "insert"
                    ? "insert 的 xpath 指容器节点，order 决定塞在第一个还是最后一个。"
                    : "补丁是加载期生效的，改完重启游戏才会看到效果。")
        }, J);
    }

    /// <summary>补丁 value 片段必须是完整元素；只漏了闭合标签就补上，补不出来返回 null。</summary>
    private static string? NormalizeFragment(string raw)
    {
        var t = raw.Trim();
        if (t.Length == 0) return null;
        if (ParsesAsFragment(t)) return t;

        var stack = new List<string>();
        foreach (Match m in Regex.Matches(t, @"<(/?)([A-Za-z_][\w.\-:]*)([^>]*?)(/?)>"))
        {
            var isClose = m.Groups[1].Value == "/";
            var selfClose = m.Groups[4].Value == "/";
            var tag = m.Groups[2].Value;
            if (selfClose || tag.StartsWith("?", StringComparison.Ordinal)) continue;
            if (isClose)
            {
                if (stack.Count > 0 && stack[^1] == tag) stack.RemoveAt(stack.Count - 1);
                else return null; // 闭合标签对不上，不猜
            }
            else stack.Add(tag);
        }
        if (stack.Count == 0) return null;

        var sb = new StringBuilder(t);
        for (var i = stack.Count - 1; i >= 0; i--) sb.Append("</").Append(stack[i]).Append('>');
        var fixedUp = sb.ToString();
        return ParsesAsFragment(fixedUp) ? fixedUp : null;
    }

    private static bool ParsesAsFragment(string frag)
    {
        try { XDocument.Parse("<root>" + frag + "</root>"); return true; }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    // 贴图占位：new_def 会给出预期的 PNG 路径，缺文件是加载期报错，
    // 所以这里直接写一张能看的占位图，让新 Def 先跑起来。
    // ------------------------------------------------------------------
    [McpServerTool, Description("在 Textures/<texPath>.png 写一张占位 PNG（默认 128×128，纯色加深色边框，一眼能看出是占位）。new_def 提示「缺 PNG 会在加载期报错」时用它补上，不用再去找素材。")]
    public static string new_texture(
        [Description("工程目录（模组根）")] string projectPath,
        [Description("贴图路径，相对 Textures/，不带扩展名，例如 Things/Item/MYFancyIngot")] string texPath,
        [Description("边长像素，默认 128（正方形）")] int size = 128,
        [Description("填充色 #RRGGBB，默认 #B08D57（暗金，在物品栏里看得清）")] string? color = null,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("同名 PNG 已存在时是否覆盖，默认 false")] bool overwrite = false)
    {
        var ver = S(version);
        var modRoot = ModBuilder.FindModRoot(projectPath) ?? projectPath;
        if (!Directory.Exists(modRoot)) return Err("mod_dir_not_found", modRoot);

        var rel = (texPath ?? "").Trim().Replace('\\', '/').Trim('/');
        if (rel.Length == 0) return Err("missing_tex_path", "texPath 不能为空，例如 Things/Item/MYFancyIngot。");
        if (rel.Split('/').Any(p => p is "." or ".."))
            return Err("invalid_tex_path", "texPath 里不能有 . 或 ..。", new { texPath = rel });

        var px = Math.Clamp(size, 8, 1024);
        var (r0, g0, b0) = ParseHex(color) ?? (0xB0, 0x8D, 0x57);

        var content = ContentDir(modRoot, ver);
        var file = Path.Combine(content, "Textures", rel.Replace('/', Path.DirectorySeparatorChar) + ".png");
        if (File.Exists(file) && !overwrite)
            return Err("file_exists", "同名贴图已存在，确认要覆盖再传 overwrite:true。", new { file });

        var bytes = BuildPlaceholderPng(px, r0, g0, b0);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            file,
            size = new { width = px, height = px },
            bytes = bytes.Length,
            texPath = rel,
            note = "占位图能避免加载期「找不到贴图」报错，但它就是一块纯色。真素材直接覆盖同名文件即可，路径别改。"
        }, J);
    }

    private static (byte R, byte G, byte B)? ParseHex(string? s)
    {
        var t = (s ?? "").Trim().TrimStart('#');
        if (t.Length != 6 || !Regex.IsMatch(t, "^[0-9A-Fa-f]{6}$")) return null;
        return (Convert.ToByte(t[..2], 16), Convert.ToByte(t[2..4], 16), Convert.ToByte(t[4..6], 16));
    }

    private static byte[] BuildPlaceholderPng(int size, byte r, byte g, byte b)
    {
        // 底色 + 深色边框 + 一条对角亮线：小尺寸下也一眼是占位，不像美术资源
        var dark = ((byte)(r * 0.55), (byte)(g * 0.55), (byte)(b * 0.55));
        var light = ((byte)Math.Min(255, r + 60), (byte)Math.Min(255, g + 60), (byte)Math.Min(255, b + 60));

        var raw = new byte[size * (size * 4 + 1)]; // 每行前 1 字节 filter=0
        var idx = 0;
        for (var y = 0; y < size; y++)
        {
            raw[idx++] = 0;
            for (var x = 0; x < size; x++)
            {
                var border = x < 2 || y < 2 || x >= size - 2 || y >= size - 2;
                var diag = Math.Abs(x - y) <= 1;
                var (cr, cg, cb) = border ? dark : (diag ? light : (r, g, b));
                raw[idx++] = cr; raw[idx++] = cg; raw[idx++] = cb; raw[idx++] = 255;
            }
        }

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw, 0, raw.Length);
            compressed = ms.ToArray();
        }

        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        var ihdr = new byte[13];
        WriteBE(ihdr, 0, (uint)size);
        WriteBE(ihdr, 4, (uint)size);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", compressed);
        WriteChunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void WriteBE(byte[] buf, int offset, uint value)
    {
        buf[offset] = (byte)(value >> 24);
        buf[offset + 1] = (byte)(value >> 16);
        buf[offset + 2] = (byte)(value >> 8);
        buf[offset + 3] = (byte)value;
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBE(len, 0, (uint)data.Length);
        s.Write(len, 0, 4);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes, 0, 4);
        s.Write(data, 0, data.Length);
        var crcInput = new byte[4 + data.Length];
        Buffer.BlockCopy(typeBytes, 0, crcInput, 0, 4);
        Buffer.BlockCopy(data, 0, crcInput, 4, data.Length);
        var crc = new byte[4];
        WriteBE(crc, 0, Crc32(crcInput));
        s.Write(crc, 0, 4);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var bt in data) c = CrcTable[(c ^ bt) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
