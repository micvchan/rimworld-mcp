using System.ComponentModel;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

        if (res.ExitCode != 0)
        {
            var head = string.Join("\n", res.StdOut.Split('\n').Where(l => l.Contains(": error ")).Take(8));
            return (false, res.OutputDll, new List<ApiIssue>(), head.Length > 0 ? head : "编译失败，看 stdout");
        }

        var idx = RefIndex.Build(Root, Path.Combine(Root, ver), ver);
        var issues = ModChecks.Dedup(
            ApiChecker.Check(res.OutputDll, idx, ver)
                .Concat(ModChecks.CheckHarmonyTargets(res.OutputDll, idx)).ToList());
        return (true, res.OutputDll, issues, null);
    }

    [McpServerTool, Description("一键开发循环：编译 → 装进对应版本的 Assemblies（旧 DLL 自动备份）→ 可选启动一次冒烟。把 build_mod / install_dll / smoke_test 三步合成一次调用，并给出每步的结论。不传 confirm 只回计划、不写盘；编译失败就停在编译，不会把在跑的模组写坏。")]
    public static string dev_cycle(
        [Description("工程目录（模组根，或其下 Source）")] string projectPath,
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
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
                wouldBuild = new { projectPath = modRoot, extraRefs = extraRefs ?? "" },
                wouldInstall = install ? new { destDir, renameTo = renameTo ?? "<沿用 DLL 名>" } : null,
                wouldLaunch = launch ? new { waitSeconds = Math.Clamp(waitSeconds, 5, 900) } : null,
                note = "dryRun 不编译不写盘。要真跑再调一次并传 confirm:true。"
            }, J);
        }

        var extra = string.IsNullOrWhiteSpace(extraRefs)
            ? null
            : extraRefs!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(File.Exists).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["version"] = ver,
            ["modRoot"] = modRoot
        };

        BuildResult res;
        try { res = ModBuilder.Build(Root, ver, modRoot, extra); }
        catch (Exception ex) { return Err("build_failed", ex.Message, new { modRoot }); }

        payload["build"] = new
        {
            ok = res.ExitCode == 0,
            errors = res.Errors,
            warnings = res.Warnings,
            outputDll = res.OutputDll,
            method = res.Method,
            durationMs = res.DurationMs,
            stdout = Truncate(res.StdOut, 2500)
        };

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
            payload["install"] = new
            {
                installed = dest,
                backup,
                sizeBytes = new FileInfo(dest).Length,
                missing = check.Count,
                note = check.Count > 0 ? "装上的 DLL 仍有缺类型/成员，进游戏会炸" : "引用全部能解析"
            };
            if (check.Count > 0)
            {
                payload["ok"] = false;
                payload["hint"] = backup != null ? $"回滚：把 {backup} 复制回 {dest}" : "这次没有旧 DLL 可回滚，先修 API 再重装。";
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
}
