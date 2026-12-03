using System.ComponentModel;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol.Server;
using RimworldLoadoutServer.Services;

namespace RimworldLoadoutServer;

/// <summary>
/// 「先看看有没有事」这一层的工具：一键体检、资源缺失、客户端配置。
/// 都是只读或纯文本生成，不写 ModsConfig、不动模组目录。
/// </summary>
[McpServerToolType]
internal static class DiagnoseTools
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private static string Root(string? root) =>
        string.IsNullOrWhiteSpace(root) ? RimWorldPaths.Root : root!;

    private static string Json(object o) => JsonSerializer.Serialize(o, JsonOpts);

    // ────────────────────────────── 一键体检 ──────────────────────────────

    [McpServerTool(Name = "full_check", ReadOnly = true, Idempotent = true),
     Description("一次跑完只读体检：排序（重复 packageId / 缺依赖 / 版本不符 / 声明冲突）、packageId 顶替、内容指纹变化、最新存档与当前配置的匹配，汇总成一个总判定（clean / review / blocking）和一份按严重程度排序的待修清单。适合「先看看这台机器有没有事」；单项细节仍用 check_load_order / check_shadow / check_fingerprint / check_save。不改任何文件。")]
    public static string FullCheck(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("每节最多列多少条，默认 10")] int top = 10,
        [Description("是否顺便检查最新存档与当前配置，默认 true")] bool includeSave = true,
        [Description("是否比对内容指纹台账，默认 true（没台账时只提示，不算问题）")] bool includeFingerprint = true,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var sw = Stopwatch.StartNew();
        var cat = LoadoutCatalog.Build(r, version);

        var sections = new List<object>();
        var next = new List<string>();
        int errors = 0, warnings = 0;

        // ① 排序
        var order = LoadoutAnalyzer.CheckOrder(cat);
        var oe = order.Count(i => i.Severity == "error" && !i.Waived);
        var ow = order.Count(i => i.Severity == "warning" && !i.Waived);
        errors += oe;
        warnings += ow;
        sections.Add(new
        {
            name = "load_order",
            level = oe > 0 ? "error" : ow > 0 ? "warning" : "ok",
            headline = oe > 0 ? $"{oe} 个排序硬错误" : ow > 0 ? $"{ow} 条排序警告" : "排序没有发现问题",
            counts = new { errors = oe, warnings = ow, waived = order.Count(i => i.Waived) },
            top = order.Where(i => !i.Waived)
                .OrderBy(i => i.Severity == "error" ? 0 : 1)
                .Take(top)
                .Select(i => new { severity = i.Severity, code = i.Code, packageId = i.PackageId, mod = i.Mod, message = i.Message })
                .ToArray()
        });
        if (oe > 0)
            next.Add("先修排序硬错误（重复 packageId / 缺依赖 / 版本不符），再启动游戏；逐条说明用 check_load_order。");

        // ② packageId 顶替
        var shadow = ShadowFor(r, version, cat);
        if (shadow.High > 0) errors += shadow.High;
        else if (shadow.Medium > 0) warnings += 1;
        sections.Add(new
        {
            name = "package_id_shadow",
            level = shadow.High > 0 ? "error" : shadow.Medium > 0 ? "warning" : "ok",
            headline = shadow.High > 0
                ? $"{shadow.High} 组 packageId 会在加载路径上撞车"
                : shadow.Medium > 0 ? $"{shadow.Medium} 组休眠冲突（相关 id 当前未启用）" : "没有 packageId 撞车",
            counts = new { high = shadow.High, medium = shadow.Medium, suspicious = shadow.Suspicious.Count },
            top = shadow.Groups.Where(g => g.Risk == "high").Take(top).Select(g => new
            {
                packageId = g.PackageId,
                why = g.Why,
                copies = g.Copies.Select(c => new { folder = c.Folder, source = c.Source, idEnabled = c.IdEnabled, enumerationIndex = c.EnumerationIndex }).ToArray()
            }).ToArray()
        });
        if (shadow.High > 0)
            next.Add("处理 packageId 撞车后再启动：游戏按目录顺序取第一个匹配的副本，未启用的副本也可能顶掉你要的那份。用 check_shadow 看副本明细。");

        // ③ 内容指纹
        if (includeFingerprint)
        {
            var ledger = ModGuard.LoadLedger(r, version);
            if (ledger == null)
            {
                sections.Add(new
                {
                    name = "fingerprint",
                    level = "info",
                    headline = "还没有指纹台账，无法判断模组内容有没有被换过",
                    counts = new { entries = 0 },
                    top = Array.Empty<object>()
                });
                next.Add("确认存档能载入后跑 save_baseline(confirm=true, saveVerified=true)，之后 check_fingerprint 才有比对基准。");
            }
            else
            {
                var diff = ModGuard.Compare(cat, ledger);
                var changed = diff.Count("changed");
                var bad = diff.Count("shadow") + diff.Count("repackaged");
                if (bad > 0) errors += bad;
                else if (changed > 0) warnings += 1;
                sections.Add(new
                {
                    name = "fingerprint",
                    level = bad > 0 ? "error" : changed > 0 ? "warning" : "ok",
                    headline = bad > 0
                        ? $"{bad} 个模组出现 packageId 层面的异常（新副本 / 整包换名）"
                        : changed > 0 ? $"{changed} 个模组的内容变了" : "与台账一致",
                    counts = new { compared = diff.Compared, hashed = diff.Hashed, changed, shadow = diff.Count("shadow"), repackaged = diff.Count("repackaged"), gone = diff.Gone.Count },
                    top = diff.Changes.OrderBy(c => c.Kind == "shadow" ? 0 : c.Kind == "repackaged" ? 1 : 2)
                        .Take(top).Select(c => new { kind = c.Kind, packageId = c.PackageId, folder = c.Folder, detail = c.Detail }).ToArray()
                });
                if (bad > 0)
                    next.Add("指纹报出 shadow / repackaged：先查清这些副本从哪来，别急着启动；用 check_fingerprint 看 detail。");
                else if (changed > 0)
                    next.Add("内容有变化的模组如果是你刚更新的就正常；否则先 scan_mod（rimworld-build）扫一遍再启用。");
            }
        }

        // ④ 最新存档
        if (includeSave)
        {
            var save = CheckLatestSave(r, version, cat);
            if (save == null)
            {
                sections.Add(new
                {
                    name = "save",
                    level = "info",
                    headline = "没找到该版本的存档，跳过存档匹配",
                    counts = new { },
                    top = Array.Empty<object>()
                });
            }
            else
            {
                var section = save.Value.Section;
                var clause = save.Value.Next;
                if (save.Value.MissingCount > 0) warnings += 1;
                sections.Add(section);
                if (save.Value.MissingCount > 0 && clause != null) next.Add(clause);
            }
        }

        var level = errors > 0 ? "blocking" : warnings > 0 ? "review" : "clean";
        var summary = level switch
        {
            "blocking" => "有必须先处理的问题：现在启动会缺 Def、或会加载到不该加载的副本。",
            "review" => "能启动，但有需要确认的地方（存档不匹配 / 模组内容变化 / 休眠冲突）。",
            _ => "这批只读检查没有发现问题。"
        };

        return Json(new
        {
            version,
            root = r,
            mods = new { total = cat.Mods.Count, active = cat.Mods.Count(m => m.Active) },
            level,
            summary,
            sections,
            next = next.Count > 0 ? next : null,
            durationMs = sw.ElapsedMilliseconds,
            note = "全部只读：不改 ModsConfig、不动模组目录、不加载模组程序集。"
        });
    }

    private static (object Section, string? Next, int MissingCount)? CheckLatestSave(string r, string version, LoadoutCatalog cat)
    {
        var savePath = LatestSave(r, version);
        if (savePath == null) return null;

        var save = LoadoutAnalyzer.ReadSave(savePath);
        if (!string.IsNullOrEmpty(save.ParseError))
            return (new { name = "save", level = "info", headline = "存档头解析失败：" + save.ParseError, counts = new { }, top = Array.Empty<object>() }, null, 0);

        var active = new HashSet<string>(cat.ActiveIds, StringComparer.OrdinalIgnoreCase);
        var missing = save.ModIds.Where(id => !active.Contains(id)).ToList();
        var missingNotInstalled = missing.Where(id => cat.ByPackage(id) == null).ToList();

        return (new
        {
            name = "save",
            level = missing.Count == 0 ? "ok" : "warning",
            headline = missing.Count == 0
                ? "最新存档与当前配置匹配，可以载入"
                : $"{missing.Count} 个存档用到的模组没启用（其中 {missingNotInstalled.Count} 个本机没装）",
            counts = new { modCount = save.ModCount, activeCount = cat.ActiveIds.Count, missingFromConfig = missing.Count, notInstalled = missingNotInstalled.Count },
            top = missing.Take(10).Select(id => new { packageId = id, name = cat.ByPackage(id)?.Name, installed = cat.ByPackage(id) != null }).ToArray(),
            save = new { path = savePath, name = save.Name, gameVersion = save.GameVersion }
        },
        missing.Count > 0 ? "存档里有没启用的模组：先 check_save 看是「没装」还是「只是没勾」，再决定补装还是清理。" : null,
        missing.Count);
    }

    private static string? LatestSave(string r, string version)
    {
        var dir = Path.Combine(r, version + "-SaveData", "Saves");
        if (!Directory.Exists(dir)) return null;
        return new DirectoryInfo(dir).GetFiles("*.rws")
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    private static ModGuard.ShadowReport ShadowFor(string r, string version, LoadoutCatalog cat)
    {
        var workshop = WorkshopIndex.Get(r);
        var all = new List<ModMeta>(cat.Mods);
        var seen = new HashSet<string>(cat.Mods.Select(m => Key(m.Dir)), StringComparer.OrdinalIgnoreCase);
        foreach (var w in workshop.Mods)
        {
            var meta = LoadoutCatalog.ReadMeta(w.Dir, version);
            if (!seen.Add(Key(meta.Dir))) continue;
            meta.Source = "workshop";
            all.Add(meta);
        }

        foreach (var m in all)
        {
            if (m.Active) continue;
            var idx = cat.ActiveIds.FindIndex(a => string.Equals(a, m.PackageId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) { m.Active = true; m.OrderIndex = idx; }
        }

        return ModGuard.BuildShadow(cat, all);
    }

    private static string Key(string dir)
    {
        try { return Path.GetFullPath(dir).TrimEnd('\\').ToLowerInvariant(); }
        catch { return (dir ?? "").TrimEnd('\\').ToLowerInvariant(); }
    }

    // ────────────────────────────── 资源检查 ──────────────────────────────

    [McpServerTool(Name = "check_assets", ReadOnly = true, Idempotent = true),
     Description("查贴图引用是否落空：静态扫启用模组（含 Core 与 DLC）Defs 里的 texPath / texturePath，核对所有已启用模组的 Textures 目录与 <版本>\\Assets.zip 里的原版打包贴图，报告找不到文件的路径（指向哪个 Def、哪个模组）、按模组汇总、大小写不一致、0 字节文件，以及同一张贴图被多个模组重复提供。600+ 模组约 10–20 秒。只读 XML 与文件名，不加载程序集、不渲染。")]
    public static string CheckAssets(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("只查名称或 packageId 匹配这个正则的模组，可选")] string? filter = null,
        [Description("每类最多列多少条，默认 30")] int top = 30,
        [Description("把工坊里已启用的模组也算进来，默认 true")] bool includeWorkshop = true,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var cat = LoadoutCatalog.Build(r, version);
        var report = AssetIndex.Scan(r, version, cat, filter, top, includeWorkshop);

        return Json(new
        {
            version,
            scope = new
            {
                mods = report.ModsScanned,
                defFiles = report.DefFiles,
                textureFiles = report.TextureFiles,
                references = report.References,
                distinctPaths = report.DistinctPaths
            },
            missing = report.Missing,
            caseMismatch = report.CaseMismatch,
            emptyFiles = report.EmptyFiles,
            duplicatePaths = report.DuplicatePaths,
            missingByMod = report.MissingByMod.OrderByDescending(kv => kv.Value).Take(12)
                .Select(kv => new { packageId = kv.Key, missing = kv.Value }).ToArray(),
            missingList = report.MissingList.Select(Dto).ToArray(),
            caseList = report.CaseList.Select(Dto).ToArray(),
            emptyList = report.EmptyList.Select(Dto).ToArray(),
            duplicates = report.Duplicates.Select(d => new { texPath = d.path, providers = d.providers.ToArray() }).ToArray(),
            errors = report.Errors.Count > 0 ? report.Errors : null,
            durationMs = report.DurationMs,
            verdict = report.Missing == 0
                ? (report.CaseMismatch == 0 ? "贴图引用全部有着落" : $"没有缺失，但有 {report.CaseMismatch} 条大小写不一致（打包到 Linux/macOS 会失效）")
                : $"有 {report.Missing} 条贴图路径找不到文件：缺图在游戏里表现为粉图/白图/占位块，日志里往往只说「找不到纹理」",
            howToRead = new
            {
                path = "texPath 是模组里的相对路径，实际文件应为 <该模组或任一启用模组>/Textures/<path>.png（或 .dds）。",
                scope = "只统计「已启用」模组提供的贴图；贴图在没启用的模组里，同样算缺失。",
                limits = "只核对引用与文件名，不判断贴图内容对不对；Patches/ 下的动态引用不参与。"
            },
            note = "只读；不加载程序集、不写任何文件。"
        });

        static object Dto(AssetIssue i) => new
        {
            packageId = i.PackageId,
            mod = i.Mod,
            defType = i.DefType,
            defName = i.DefName,
            texPath = i.TexPath,
            actualCase = i.ActualCase
        };
    }

    // ────────────────────────────── 客户端配置 ──────────────────────────────

    [McpServerTool(Name = "emit_client_config", ReadOnly = true, Idempotent = true),
     Description("生成 MCP 客户端配置：按解压目录推断三个 exe 位置，输出可直接粘贴的 mcpServers JSON 片段（含 RIMWORLD_ROOT 环境变量），并给出常见客户端该贴到哪里。解决「下载了但不会接」的问题。只读，不写任何客户端配置文件。")]
    public static string EmitClientConfig(
        [Description("目标客户端：claude / cline / cherry / generic / all，默认 all（片段通用，区别只在贴哪里）")] string client = "all",
        [Description("解压目录（含三个 exe 或其子目录）；不传则用当前服务所在目录推断")] string? serverDir = null,
        [Description("RimWorld 项目根目录，会写进配置的 RIMWORLD_ROOT；不传则用当前解析到的根目录")] string? root = null,
        [Description("游戏版本，只用于提示文案，默认 1.7")] string version = "1.7")
    {
        var r = Root(root);
        var exes = new (string Id, string File, string What)[]
        {
            ("rimworld-log", "RimworldLogServer.exe", "日志归因"),
            ("rimworld-loadout", "RimworldLoadoutServer.exe", "清单/排序/存档"),
            ("rimworld-build", "RimworldBuildServer.exe", "构建/API 检查")
        };

        var servers = new Dictionary<string, object>();
        var resolved = new List<object>();
        var missing = new List<string>();

        foreach (var e in exes)
        {
            var path = FindExe(serverDir, e.File);
            if (path == null) missing.Add(e.File);
            resolved.Add(new { id = e.Id, what = e.What, exe = e.File, path, found = path != null });
            servers[e.Id] = new
            {
                command = path ?? $@"<解压目录>\{e.File}",
                args = Array.Empty<string>(),
                env = new Dictionary<string, string> { ["RIMWORLD_ROOT"] = r }
            };
        }

        var snippet = JsonSerializer.Serialize(new { mcpServers = servers },
            new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var key = (client ?? "all").Trim().ToLowerInvariant();
        var where = new Dictionary<string, object>
        {
            ["claude"] = new
            {
                file = @"%APPDATA%\Claude\claude_desktop_config.json",
                how = "整份文件就是 {\"mcpServers\":{…}}；已有内容时把三个条目并入现有 mcpServers，不要整份覆盖。改完完全退出 Claude 再启动。"
            },
            ["cline"] = new
            {
                file = "Cline → MCP Servers → Installed → Configure MCP Servers（cline_mcp_settings.json）",
                how = "把三个条目并进 mcpServers 后保存，Cline 会自动重连。"
            },
            ["cherry"] = new
            {
                file = "Cherry Studio → 设置 → MCP 服务器 → 添加 → 从 JSON 导入",
                how = "粘贴整段 JSON；导入后确认三个服务都是绿色。"
            },
            ["generic"] = new
            {
                file = "任何读 mcpServers 的客户端",
                how = "command 必须是 exe 的绝对路径；env 里的 RIMWORLD_ROOT 指向含 1.7 子目录的父目录。"
            }
        };

        var steps = new List<string>
        {
            @"① 解压 self-contained 包，记住三个 exe 所在目录（例如 D:\Tools\rimworld-mcp）。",
            "② 把下面 json 里的路径换成你本机路径（找不到时会写成 <解压目录>\\… 占位）。",
            @"③ 配好后重启客户端，让它列出工具：能看到 rimworld-log / rimworld-loadout / rimworld-build 三组就通了。",
            "④ 第一句话可以说：「用 rimworld-loadout 跑 full_check，版本 1.7」。"
        };

        object payload = key == "all"
            ? where
            : where.TryGetValue(key, out var w) ? w : where;

        return Json(new
        {
            root = r,
            version,
            client = key,
            json = snippet,
            servers = resolved,
            missingExes = missing.Count > 0 ? missing : null,
            whereToPaste = payload,
            steps,
            note = missing.Count > 0
                ? "有 exe 没找到：确认 serverDir 指向解压后的目录（三个 exe 可能分别在三个同名子目录里）。"
                : "三个 exe 都找到了，路径可以直接用。"
        });
    }

    private static string? FindExe(string? hint, string fileName)
    {
        var starts = new List<string>();
        if (!string.IsNullOrWhiteSpace(hint)) starts.Add(hint!);
        starts.Add(AppContext.BaseDirectory);

        foreach (var raw in starts)
        {
            string start;
            try { start = Path.GetFullPath(raw); } catch { continue; }

            // 从起点逐级往上，找同名 exe：先看目录本身，再看它的 src\ 子目录（源码布局下三个服务各在自己的 bin 里）。
            var node = start.TrimEnd('\\');
            for (var up = 0; up < 6 && !string.IsNullOrEmpty(node); up++)
            {
                var direct = Path.Combine(node, fileName);
                if (File.Exists(direct)) return direct;

                var found = Scan(Path.Combine(node, "src"), fileName);
                if (found != null) return found;

                node = ParentOf(node)?.TrimEnd('\\') ?? string.Empty;
            }
        }
        return null;
    }

    private static string? ParentOf(string dir)
    {
        try { return Directory.GetParent(dir.TrimEnd('\\'))?.FullName; }
        catch { return null; }
    }

    private static string? Scan(string? dir, string fileName)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
        try
        {
            return Directory.EnumerateFiles(dir, fileName, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { return null; }
    }
}
