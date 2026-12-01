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
}
