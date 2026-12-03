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
     Description("一次跑完只读体检：排序（重复 packageId / 缺依赖 / 版本不符 / 声明冲突）、packageId 顶替、内容指纹变化、最新存档与当前配置的匹配，汇总成一个总判定（clean / review / blocking）和一份按严重程度排序的待修清单。适合「先看看这台机器有没有事」；单项细节仍用 check_load_order / check_shadow / check_fingerprint / check_save。deep 可以按档加：defs 并上存档 Def 对账（save_defs，约 10 秒），patches 并上 Harmony 补丁重叠（patch_overlap，约 3 秒），both 两项都跑（十几秒）；默认 off。加了要读存档 XML 或全部启用模组的 DLL。不改任何文件。")]
    public static string FullCheck(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("每节最多列多少条，默认 10")] int top = 10,
        [Description("是否顺便检查最新存档与当前配置，默认 true")] bool includeSave = true,
        [Description("是否比对内容指纹台账，默认 true（没台账时只提示，不算问题）")] bool includeFingerprint = true,
        [Description("要不要连深层检查一起跑：off（默认）/ defs（存档 Def 对账，约 10 秒）/ patches（补丁重叠，约 3 秒）/ both（两项都跑）。开了要读存档 XML 和所有启用模组的 DLL")] string deep = "off",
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

        // ⑤ 深度项：存档 Def 对账 / Harmony 补丁重叠，按 deep 的档位任选
        var deepMode = (deep ?? "off").Trim().ToLowerInvariant();
        if (deepMode is "true" or "on" or "all") deepMode = "both";
        if (deepMode is not ("off" or "defs" or "patches" or "both"))
        {
            next.Add($"deep 只认 off / defs / patches / both，这次收到「{deep}」，按 off 跑了。");
            deepMode = "off";
        }

        if (deepMode is "defs" or "both")
        {
            var (defsSection, defsWarning, defsNext) = DeepSaveDefs(r, version, top);
            if (defsSection != null) sections.Add(defsSection);
            if (defsWarning) warnings += 1;
            if (defsNext != null) next.Add(defsNext);
        }

        if (deepMode is "patches" or "both")
        {
            var (patchSection, patchNext) = DeepPatchOverlap(r, version, top);
            if (patchSection != null) sections.Add(patchSection);
            if (patchNext != null) next.Add(patchNext);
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

    /// <summary>
    /// full_check 的深度项一：直接调 save_defs 拿结果，只取汇总和几条代表项。
    /// 走同一个工具方法，数字不会和单独调用不一致。
    /// </summary>
    private static (object? Section, bool Warning, string? Next) DeepSaveDefs(string r, string version, int top)
    {
        string raw;
        try { raw = SaveDefsAudit(version, null, Math.Clamp(top, 1, 5), null, true, true, r); }
        catch (Exception ex)
        {
            return (new { name = "defs", level = "info", headline = "存档 Def 对账没跑起来：" + ex.Message, counts = new { }, top = Array.Empty<object>() }, false, null);
        }

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err))
            return (new
            {
                name = "defs",
                level = "info",
                headline = "跳过存档 Def 对账：" + (root.TryGetProperty("message", out var msg) ? msg.GetString() : err.GetString()),
                counts = new { },
                top = Array.Empty<object>()
            }, false, null);

        var missing = root.GetProperty("missing").GetInt32();
        var unexplained = root.GetProperty("unexplained").GetInt32();
        var attributed = root.GetProperty("attributedToDisabledMods").GetInt32();
        var generated = root.GetProperty("codeGenerated").GetInt32();
        var inMods = root.GetProperty("codeGeneratedInMods").GetInt32();

        var section = new
        {
            name = "defs",
            level = unexplained > 0 ? "warning" : "ok",
            headline = unexplained > 0
                ? $"{missing} 个 def 没有定义，其中 {unexplained} 个连已安装模组里都找不到"
                : missing == 0
                    ? "存档引用的 Def 全都有定义"
                    : $"{missing} 个 def 没有定义，但都解释得通（代码生成 / 装在没启用的模组里）",
            counts = new { missing, attributedToDisabledMods = attributed, codeGenerated = generated, codeGeneratedInMods = inMods, unexplained },
            elapsedMs = root.TryGetProperty("elapsedMs", out var e1) ? e1.GetInt64() : 0,
            top = root.GetProperty("top").Clone()
        };

        var nextText = unexplained > 0
            ? $"存档里有 {unexplained} 个 def 既没定义、也不在已安装模组里：用 save_defs 看具体是哪些，确认是不是删过模组。"
            : null;
        return (section, unexplained > 0, nextText);
    }

    /// <summary>
    /// full_check 的深度项二：Harmony 补丁重叠。重叠本身只是风险信号，所以这一节只给 info，不抬总判定。
    /// </summary>
    private static (object? Section, string? Next) DeepPatchOverlap(string r, string version, int top)
    {
        string raw;
        try { raw = PatchOverlap(version, null, Math.Clamp(top, 1, 5), true, 2, r); }
        catch (Exception ex)
        {
            return (new { name = "patches", level = "info", headline = "Harmony 补丁扫描没跑起来：" + ex.Message, counts = new { }, top = Array.Empty<object>() }, null);
        }

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err))
            return (new
            {
                name = "patches",
                level = "info",
                headline = "跳过补丁扫描：" + (root.TryGetProperty("message", out var msg) ? msg.GetString() : err.GetString()),
                counts = new { },
                top = Array.Empty<object>()
            }, null);

        int Get(string name) => root.TryGetProperty(name, out var v) ? v.GetInt32() : 0;

        var dlls = Get("dlls");
        var withPatches = Get("dllsWithPatches");
        var targets = Get("targets");
        var patches = Get("patches");
        var overlap = Get("overlapTargets");
        var hot = Get("hotTargets");
        var manual = Get("manualTargets");

        var section = new
        {
            name = "patches",
            level = "info",
            headline = overlap == 0
                ? "没有两个以上模组补同一个方法"
                : $"{overlap} 个方法被两个以上模组同时补，{hot} 个有三个以上",
            counts = new { dlls, dllsWithPatches = withPatches, targets, patches, overlapTargets = overlap, hotTargets = hot, manualTargets = manual },
            elapsedMs = root.TryGetProperty("elapsedMs", out var e2) ? e2.GetInt64() : 0,
            top = root.GetProperty("groups").Clone()
        };

        var nextText = hot > 0
            ? $"{hot} 个方法被 3 个以上模组同时补：装齐之后如果出现「单独装没事、一起装就崩」，优先从这些方法所在模组里二分。"
            : null;
        return (section, nextText);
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

    // ────────────────────────────── 存档 Def 审计 ──────────────────────────────

    [McpServerTool(Name = "save_defs", ReadOnly = true, Idempotent = true),
     Description("核对存档里的 Def 引用：把 .rws 中每一处 <def>X</def> 和当前启用配置（Core / DLC / 启用模组的 Defs 与 Patches）里出现过的 defName 对账，列出存档要用、现在却没有定义的项，并回头查这些定义是不是待在某个「存档里列了、但你没启用」的模组里；还是模组在代码里 new 出来的（去启用模组 DLL 的字节里找这个名字，找到就标出来源模组）。适合「读档报 Could not find Def / 东西变红字 / 建筑消失」。只读存档、XML 与 DLL 字节，不加载游戏程序集、不改存档。")]
    public static string SaveDefsAudit(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("存档绝对路径；不传则取该版本 Saves 目录下最新的一份")] string? path = null,
        [Description("最多列多少条缺失项，默认 25")] int top = 25,
        [Description("只看名字包含该字符串的缺失项（不区分大小写）")] string? filter = null,
        [Description("是否到未启用模组里找定义归属，默认 true；关掉会快一些但只说「没定义」")] bool searchDisabled = true,
        [Description("是否去启用模组的 DLL 里找这些 defName 常量，用来判定「模组代码生成」，默认 true")] bool checkCode = true,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var savePath = string.IsNullOrWhiteSpace(path) ? LatestSave(r, version) : path!;
        if (string.IsNullOrWhiteSpace(savePath) || !File.Exists(savePath))
            return Json(new
            {
                error = "save_not_found",
                message = $"没有找到存档：{savePath}",
                hint = $@"传 path，或确认 {r}\{version}-SaveData\Saves 下有 .rws"
            });

        var sw = Stopwatch.StartNew();
        string text;
        try { text = SaveDefs.ReadText(savePath); }
        catch (Exception ex) { return Json(new { error = "save_read_failed", message = ex.Message, save = savePath }); }

        var cat = LoadoutCatalog.Build(r, version);
        var (defined, defFiles) = SaveDefs.Inventory(r, version, cat);
        var refs = SaveDefs.References(text);
        var saveIds = SaveDefs.SaveModIds(text);

        var activeIds = new HashSet<string>(cat.ActiveIds, StringComparer.OrdinalIgnoreCase);
        var missing = refs.Where(x => !defined.Contains(x.DefName)).ToList();
        if (!string.IsNullOrWhiteSpace(filter))
            missing = missing.Where(x => x.DefName.Contains(filter!, StringComparison.OrdinalIgnoreCase)).ToList();

        // 只在「存档里列了、当前没启用」的模组里找归属：这是最可能的原因，也把搜索面收窄到几个目录。
        var candidates = searchDisabled
            ? cat.Mods.Where(m => !m.Active && Directory.Exists(m.Dir)).ToList()
            : new List<ModMeta>();
        var disabledIndex = candidates.Count > 0 && missing.Count > 0
            ? SaveDefs.Index(candidates)
            : new Dictionary<string, ModMeta>(StringComparer.Ordinal);

        foreach (var m in missing)
        {
            if (!disabledIndex.TryGetValue(m.DefName, out var owner)) continue;
            m.Owner = string.IsNullOrWhiteSpace(owner.Name) ? owner.Folder : owner.Name;
            m.OwnerPackageId = owner.PackageId;
        }

        var attributed = missing.Count(m => m.Owner.Length > 0);
        var orphan = missing.Count - attributed;
        var saveOnlyMods = saveIds.Count(id => !activeIds.Contains(id));

        // 这几类 def 是游戏在代码里按 ThingDef / 技能 / 配方现生成的，XML 里本来就搜不到，不该当成问题。
        static string? Generated(string name)
        {
            if (name.StartsWith("Blueprint_", StringComparison.Ordinal) || name.StartsWith("Frame_", StringComparison.Ordinal))
                return "蓝图/框架（由 ThingDef 生成）";
            if (name.StartsWith("Corpse_", StringComparison.Ordinal) || name.StartsWith("Meat_", StringComparison.Ordinal))
                return "尸体/肉（由 ThingDef 生成）";
            if (name.StartsWith("Aptitude", StringComparison.Ordinal)) return "资质特质（由技能生成）";
            if (name.StartsWith("Techprint_", StringComparison.Ordinal)) return "图纸（由配方生成）";
            if (name.StartsWith("ChemicalDependency_", StringComparison.Ordinal) || name.StartsWith("AddictionImmune_", StringComparison.Ordinal))
                return "成瘾/免疫特质（由化学与药物生成）";
            return null;
        }

        // 命名族解释不了的那些，再去启用模组的 DLL 字符串里找：defName 如果作为常量出现在某个程序集里，
        // 基本就是那个模组在代码里 new 出来的（XML 里当然搜不到）。
        var codeHits = new Dictionary<string, string>(StringComparer.Ordinal);
        var codeDlls = 0;
        if (checkCode)
        {
            var orphans = missing.Where(m => Generated(m.DefName) == null && m.Owner.Length == 0)
                .Select(m => m.DefName).ToList();
            if (orphans.Count > 0)
            {
                var dlls = ActiveDlls(cat, version);
                codeDlls = dlls.Count;
                codeHits = HarmonyMap.FindInMods(
                    dlls.Select(d => (d.Dll, string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name)).ToList(),
                    orphans);
            }
        }

        var generated = missing.Count(m => Generated(m.DefName) != null);
        var codeGeneratedMods = missing.Count(m => Generated(m.DefName) == null && codeHits.ContainsKey(m.DefName));
        var unexplained = missing.Count - attributed - generated - codeGeneratedMods;

        string? KindOf(SaveDefEntry m) =>
            Generated(m.DefName) ?? (codeHits.TryGetValue(m.DefName, out var who) ? $"模组代码生成（{who}）" : null);

        var ranked = missing.OrderByDescending(m => m.Count).ThenBy(m => m.DefName, StringComparer.Ordinal).ToList();

        return Json(new
        {
            version,
            save = savePath,
            saveMods = saveIds.Count,
            saveModsNotEnabled = saveOnlyMods,
            defined = defined.Count,
            defFiles,
            references = refs.Sum(x => x.Count),
            distinctRefs = refs.Count,
            missing = missing.Count,
            missingRefs = missing.Sum(x => x.Count),
            attributedToDisabledMods = attributed,
            codeGenerated = generated + codeGeneratedMods,
            codeGeneratedInMods = codeGeneratedMods,
            codeDlls,
            unexplained,
            top = ranked.Take(top).Select(m => new
            {
                def = m.DefName,
                count = m.Count,
                owner = m.Owner.Length > 0 ? m.Owner : null,
                ownerPackageId = m.Owner.Length > 0 ? m.OwnerPackageId : null,
                kind = KindOf(m)
            }).ToList(),
            elapsedMs = sw.ElapsedMilliseconds,
            verdict = unexplained == 0
                ? attributed == 0
                    ? "存档引用的 Def 都能解释：有定义的都有，剩下的都是代码生成的（游戏或模组）"
                    : $"{missing.Count} 个 def 没有定义，但都能对到「已安装但没启用」的模组"
                : $"{unexplained} 个 def 既没有定义、也不在已安装的模组里：读档时会报 Could not find Def，通常表现为红字、对象消失或空引用",
            note = orphan > 0
                ? "判定顺序：先看是不是游戏在代码里生成的（Blueprint_ / Frame_ / Corpse_ / Meat_ / Aptitude / Techprint_ / ChemicalDependency_ / AddictionImmune_），再去启用模组 DLL 的字符串里找（找到就标成「模组代码生成」，说明是那个模组 new 出来的），最后才落到 unexplained。"
                : "缺失项全部指向「已安装但没启用」的模组：把对应模组启用回来即可。"
        });
    }

    // ────────────────────────────── Harmony 重叠 ──────────────────────────────

    [McpServerTool(Name = "patch_overlap", ReadOnly = true, Idempotent = true),
     Description("查 Harmony 补丁重叠：从启用模组的 DLL 里读出补丁目标——[HarmonyPatch] 特性是精确读的；代码里手写 harmony.Patch(...) 的，靠扫方法体里的 ldtoken 反推，标成 manual（字节级扫描，不是完整 IL 解码，可能漏也可能多）。按「补的是同一个方法」聚合，列出被两个及以上模组同时补的方法，并标出补丁类型（prefix / postfix / transpiler / manual）。多人补同一处是「装完就崩、单独装没事」的常见来源。只读 DLL，第一次扫会慢一些，结果按文件哈希缓存。")]
    public static string PatchOverlap(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("只看目标名包含该字符串的项，例如 \"Verse.Pawn\" 或 \"Tick\"")] string? target = null,
        [Description("最多列多少组重叠，默认 20")] int top = 20,
        [Description("只统计游戏自身的类型（Verse / RimWorld），默认 true；关掉会把 UnityEngine / System 也算进来")] bool gamesOnly = true,
        [Description("最少几个模组补同一处才算重叠，默认 2")] int minMods = 2,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var sw = Stopwatch.StartNew();
        var cat = LoadoutCatalog.Build(r, version);
        var cacheDir = Path.Combine(LoadoutCatalog.StateDir(r), "harmony");

        var dlls = ActiveDlls(cat, version);

        var byTarget = new Dictionary<string, Dictionary<string, (ModMeta Mod, int Patches, HashSet<string> Kinds)>>(StringComparer.Ordinal);
        var scanned = 0;

        var patchByDll = HarmonyMap.Batch(dlls.Select(d => d.Dll).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), cacheDir, version + "-v3");
        foreach (var item in dlls)
        {
            if (!patchByDll.TryGetValue(item.Dll, out var entries) || entries.Count == 0) continue;
            scanned++;
            foreach (var e in entries)
            {
                if (gamesOnly && !(e.Target.StartsWith("Verse.", StringComparison.Ordinal) || e.Target.StartsWith("RimWorld.", StringComparison.Ordinal)))
                    continue;
                if (!string.IsNullOrWhiteSpace(target) && !e.Target.Contains(target!, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!byTarget.TryGetValue(e.Target, out var mods))
                {
                    mods = new Dictionary<string, (ModMeta, int, HashSet<string>)>(StringComparer.OrdinalIgnoreCase);
                    byTarget[e.Target] = mods;
                }
                var key = string.IsNullOrWhiteSpace(item.Mod.PackageId) ? item.Mod.Folder : item.Mod.PackageId;
                if (!mods.TryGetValue(key, out var cur))
                    cur = (item.Mod, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                mods[key] = (cur.Item1, cur.Item2 + 1, cur.Item3.Concat(e.Kinds).ToHashSet(StringComparer.OrdinalIgnoreCase));
            }
        }

        var groups = byTarget
            .Where(kv => kv.Value.Count >= Math.Max(2, minMods))
            .Select(kv => new
            {
                target = kv.Key,
                modCount = kv.Value.Count,
                patches = kv.Value.Values.Sum(v => v.Patches),
                mods = kv.Value.Values
                    .OrderByDescending(v => v.Patches)
                    .Select(v => new
                    {
                        mod = string.IsNullOrWhiteSpace(v.Mod.Name) ? v.Mod.Folder : v.Mod.Name,
                        packageId = v.Mod.PackageId,
                        patches = v.Patches,
                        kinds = v.Kinds.OrderBy(k => k, StringComparer.Ordinal).ToList()
                    }).ToList()
            })
            .OrderByDescending(g => g.modCount)
            .ThenByDescending(g => g.patches)
            .ThenBy(g => g.target, StringComparer.Ordinal)
            .ToList();

        var hot = groups.Count(g => g.modCount >= 3);
        var manualTargets = groups.Count(g => g.mods.Any(m => m.kinds.Contains("manual")));

        return Json(new
        {
            version,
            dlls = dlls.Count,
            dllsWithPatches = scanned,
            targets = byTarget.Count,
            patches = byTarget.Values.Sum(v => v.Values.Sum(x => x.Patches)),
            overlapTargets = groups.Count,
            hotTargets = hot,
            manualTargets,
            groups = groups.Take(top).ToList(),
            elapsedMs = sw.ElapsedMilliseconds,
            verdict = groups.Count == 0
                ? "没有两个以上模组补同一个方法"
                : $"{groups.Count} 个方法被多个模组同时补，其中 {hot} 个有 3 个以上模组；同一处补丁越多，装起来越容易出现「单独装没事、一起装就崩」",
            note = "特性写法（[HarmonyPatch]）优先；没有特性的、在代码里手写 harmony.Patch(...) 的，靠 IL 里的 ldtoken 找目标，标成 manual——这条是字节级扫描，不是完整 IL 解码，可能漏也可能多。transpiler 之间、两个 prefix 都返回 false 才是真冲突，重叠本身只是风险信号，定位具体冲突仍需按模组二分。"
        });
    }

    /// <summary>
    /// 当前启用配置下游戏真正会加载的 DLL：按真实路径去重（Mods 下的 junction 与工坊原件是同一份），
    /// 只取目标版本那一份（别的版本目录运行时不加载），并跳过贴图 / 音频 / 语言包 / 构建产物目录。
    /// </summary>
    private static List<(string Dll, ModMeta Mod)> ActiveDlls(LoadoutCatalog cat, string version)
    {
        var dlls = new List<(string Dll, ModMeta Mod)>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in cat.Mods)
        {
            if (!m.Active || string.IsNullOrWhiteSpace(m.Dir) || !Directory.Exists(m.Dir)) continue;
            if (!seenDirs.Add(ModGuard.RealKey(m.Dir))) continue;
            try
            {
                // 到底哪些子目录会被加载：有 LoadFolders.xml 就按它给当前版本列的子目录来，
                // 没有就按老规矩——根目录 + 当前版本目录，别的版本目录是旧版本遗留，不算。
                var allowed = AllowedSections(m, version);
                foreach (var f in ModDlls(m.Dir))
                {
                    var rel = Path.GetRelativePath(m.Dir, f).Replace('/', '\\');
                    var drop = false;
                    foreach (var part in rel.Split('\\'))
                    {
                        if (part == version || !IsVersionDir(part)) continue;
                        // 别的版本目录：只有 LoadFolders 明确给当前版本列了这个目录，才认为会被加载。
                        if (allowed != null && allowed.Any(a => a == part || a.StartsWith(part + "\\", StringComparison.OrdinalIgnoreCase)))
                            continue;
                        drop = true;
                        break;
                    }
                    if (drop) continue;
                    dlls.Add((f, m));
                }
            }
            catch { }
        }
        return dlls;
    }

    /// <summary>
    /// LoadFolders.xml 里给当前版本列的子目录（相对模组根）。没有 LoadFolders.xml 或没写当前版本条目时返回 null，
    /// 表示「按老式版本目录规则猜」——宁可多算，也不要把真在用的 DLL 漏掉。
    /// </summary>
    private static List<string>? AllowedSections(ModMeta m, string version)
    {
        var lf = Path.Combine(m.Dir, "LoadFolders.xml");
        if (!File.Exists(lf)) return null;
        try
        {
            var doc = System.Xml.Linq.XDocument.Load(lf);
            var el = doc.Root?.Elements().FirstOrDefault(e =>
                string.Equals(e.Name.LocalName, "v" + version, StringComparison.OrdinalIgnoreCase));
            if (el == null) return null;
            var list = el.Elements()
                .Select(e => e.Name.LocalName.Replace('/', '\\').Trim().TrimEnd('\\'))
                .Where(s => s.Length > 0 && s != ".")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return list.Count == 0 ? null : list;
        }
        catch { return null; }
    }

    /// <summary>目录名是不是版本号（1.3 / 1.7 / v1.6 这种），用来判断它属于哪个游戏版本。</summary>
    private static bool IsVersionDir(string name)
    {
        if (name.Length > 0 && (name[0] == 'v' || name[0] == 'V')) name = name[1..];
        if (name.Length < 3 || name.Length > 4) return false;
        var dot = name.IndexOf('.');
        if (dot < 1 || dot > 2 || name.Length - dot - 1 != 1) return false;
        foreach (var c in name)
            if (c != '.' && (c < '0' || c > '9')) return false;
        return true;
    }

    /// <summary>
    /// 只找 DLL，顺手跳过贴图 / 音频 / 语言包这些大目录——整棵模组树走一遍要七八秒，
    /// 而这些目录里不可能有程序集。
    /// </summary>
    private static IEnumerable<string> ModDlls(string modDir)
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Textures", "Sounds", "Languages", "Defs", "Patches", "Source", "obj", ".git"
        };
        var stack = new Stack<string>();
        stack.Push(modDir);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files;
            try { files = Directory.GetFiles(dir, "*.dll"); } catch { continue; }
            foreach (var f in files) yield return f;

            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var s in subs)
                if (!skip.Contains(Path.GetFileName(s))) stack.Push(s);
        }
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
