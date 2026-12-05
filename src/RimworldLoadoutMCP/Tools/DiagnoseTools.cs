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
        [Description("是否顺带看一眼最近的日志：报错总数、加载不了的类型、装补丁就失败的补丁类，并把能对上的落到已启用模组上，默认 true，约 1 秒；更细的归属（补丁类短名反查、只被提到过的模组）用 suspect")] bool includeLog = true,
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

        // ⑤ 日志：只看已有的那份 Player.log，不加载模组、不读 DLL，只做「这次启动有没有硬伤」的粗判
        if (includeLog)
        {
            var (logSection, logWarning, logNext) = LogDigest(r, version, top, cat);
            if (logSection != null)
            {
                sections.Add(logSection);
                if (logWarning) warnings += 1;
                if (logNext != null) next.Add(logNext);
            }
        }

        // ⑥ 深度项：存档 Def 对账 / Harmony 补丁重叠，按 deep 的档位任选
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

    /// <summary>
    /// full_check 的日志节：只读现有的那份 Player.log，给「这次启动有没有硬伤」一个粗判。
    /// 不做模组归属（那要读全部 DLL，留给 suspect），但把「加载不了的类型」和「装补丁就失败的补丁类」
    /// 直接摆出来——不摆出来的话，人根本不知道该去查哪个模组。
    /// </summary>
    private static (object? Section, bool Warning, string? Next) LogDigest(string r, string version, int top, LoadoutCatalog cat)
    {
        var resolved = ResolveSuspectLogEx(r, version, null);
        if (resolved == null || string.IsNullOrEmpty(resolved.Value.Path)) return (null, false, null);
        var logPath = resolved.Value.Path;

        var lines = new List<string>();
        DateTime modified;
        try
        {
            modified = new FileInfo(logPath).LastWriteTime;
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            while (!sr.EndOfStream && lines.Count < 200000) lines.Add(sr.ReadLine() ?? "");
        }
        catch { return (null, false, null); }

        var sigs = ParseErrorSignatures(lines);

        var types = new List<TypeFailure>();
        foreach (var s in sigs)
        {
            var tf = TypeFailure.Parse(s.Head);
            if (tf == null) continue;
            var same = types.FirstOrDefault(x => x.Kind == tf.Kind && x.Type == tf.Type && x.Assembly == tf.Assembly);
            if (same != null) { same.Count++; continue; }
            tf.Count = 1;
            types.Add(tf);
        }

        var installFailures = ParsePatchFailures(lines);

        // 归因：日志只点名类型或标签，落到模组靠两条线索——程序集文件名、模组名/目录名。
        // 这里不读 DLL 字节（那是 suspect 的活），只比文件名和名字，快且够用。
        var dlls = ActiveDlls(cat, version);
        string ByAssembly(string asm)
        {
            if (asm.Length == 0) return "";
            foreach (var d in dlls)
                if (Path.GetFileNameWithoutExtension(d.Dll).Equals(asm, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name;
            return "";
        }
        string AttributeToMod(string? typeName, string? other)
        {
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                var hit = ByAssembly(typeName.Split('.')[0]);
                if (hit.Length > 0) return hit;
            }
            if (string.IsNullOrWhiteSpace(other)) return "";
            var root = other.Split('/', ':', ']')[0].Trim();
            var byAsm = ByAssembly(root);
            if (byAsm.Length > 0) return byAsm;
            var label = NormKey(root);
            if (label.Length < 3) return "";
            foreach (var d in dlls)
            {
                var nm = NormKey(string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name);
                if (nm.Contains(label, StringComparison.Ordinal))
                    return string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name;
            }
            return "";
        }

        var harmony = new List<HarmonyFailure>();
        foreach (var h in ParseHarmonyFailures(lines))
        {
            var same = harmony.FirstOrDefault(x => x.Key == h.Key);
            if (same != null) { same.Count++; continue; }
            h.Count = 1;
            harmony.Add(h);
        }

        // 「已被兼容修复模组跳过」的那几条不是当前故障：单独计数，不进明细也不抬判定
        var skipped = harmony.Where(x => x.Kind == "skipped").ToList();
        harmony = harmony.Where(x => x.Kind != "skipped").ToList();

        // 日志太旧就别抬判定：它描述的是上次启动，不是现在这批模组
        var stale = DateTime.Now - modified > TimeSpan.FromDays(2);
        var hard = installFailures.Count + harmony.Count;
        var half = Math.Max(1, top / 2);

        var topItems = new List<object>();
        foreach (var h in harmony.OrderByDescending(x => x.Count).Take(half))
            topItems.Add(new
            {
                kind = "harmony_" + h.Kind,
                what = h.PatchType.Length > 0 ? h.PatchType + "." + h.PatchMethod
                     : h.Owner.Length > 0 ? h.Owner
                     : "(日志没写补丁类)",
                mod = AttributeToMod(h.PatchType, h.Owner),
                owner = h.Owner,
                target = h.Target,
                count = h.Count,
                detail = h.Reason
            });
        foreach (var p in installFailures.Take(2))
            topItems.Add(new { kind = "patching", what = p.PatcherFrame, mod = p.PatcherMod, target = p.Target, count = 1, detail = p.Error });
        foreach (var t in types.OrderByDescending(x => x.Count).Take(half))
            topItems.Add(new { kind = "type_" + t.Kind, what = t.Type, mod = AttributeToMod(t.Type, t.Assembly), target = t.Assembly, count = t.Count, detail = "" });

        var section = new
        {
            name = "log",
            level = stale ? "info" : hard > 0 ? "warning" : sigs.Count > 0 ? "info" : "ok",
            headline = stale
                ? $"日志是 {modified:MM-dd HH:mm} 的，只作参考：{sigs.Count} 条报错"
                : sigs.Count == 0
                    ? "这份日志里没有报错"
                    : $"{sigs.Count} 条报错：{types.Count} 组类型加载失败、{harmony.Count} 组装补丁时就失败",
            counts = new { errors = sigs.Count, typeFailures = types.Count, harmonyFailures = harmony.Count, harmonySkipped = skipped.Count, patchInstallFailures = installFailures.Count },
            path = logPath,
            modified = modified.ToString("yyyy-MM-dd HH:mm:ss"),
            stale,
            top = topItems.Take(Math.Max(1, top)).ToArray()
        };

        string? nextText = null;
        if (!stale && hard > 0)
            nextText = $"日志里有 {types.Count} 组类型加载失败、{harmony.Count} 组装补丁就失败——这两种没落到模组身上之前没法动手，跑 suspect 拿归属。";
        return (section, !stale && hard > 0, nextText);
    }

    // ────────────────────────── 冲突候选：日志 × 补丁重叠 ──────────────────────────
    [McpServerTool(Name = "suspect", ReadOnly = true, Idempotent = true),
     Description("给一份日志，回答「最可能是哪几个模组在打架」：把报错栈帧里的「类型.方法」拿去和 patch_overlap 的数据对齐——这个方法被几个模组、以什么方式（prefix / postfix / transpiler / manual）补过，多条不同报错都落在同一处的排前面。只出候选和依据，不下判定：栈帧落在原版方法上不等于补丁有错，transpiler 改坏也可能崩在别处，结论要用二分验证。只读日志和 DLL。")]
    public static string Suspect(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("日志绝对路径；不传则按 <root>/<ver>-SaveData/Player.log → RimDoctor 日志 → ArchoMonitor → LocalLow 的 Player.log 依次取最新")] string? path = null,
        [Description("最多读多少行，默认 200000")] int maxLines = 200000,
        [Description("最多列多少个候选目标、多少组报错（topErrors）、多少组类型加载失败（typeFailures），默认 10，上限 50；被截断时会在 next 里写明总数")] int top = 10,
        [Description("至少几个模组补同一处才算候选，默认 2")] int minMods = 2,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var sw = Stopwatch.StartNew();
        var resolved = ResolveSuspectLogEx(r, version, path);
        var logPath = resolved?.Path;
        if (logPath == null)
            return Json(new { error = "log_not_found", message = $"没找到日志：{path ?? "(自动)"}。先跑一次游戏，或用 list_logs 看有哪些。" });

        var info = new FileInfo(logPath);
        var lines = new List<string>();
        var read = 0;
        try
        {
            // 日志可能正被游戏 / RimArcho 打开着，必须允许共享读写
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            while (!sr.EndOfStream && read++ < Math.Max(1000, maxLines))
                lines.Add(sr.ReadLine() ?? "");
        }
        catch (Exception ex)
        {
            return Json(new { error = "log_read_failed", message = $"读不了这份日志：{ex.Message}", log = logPath });
        }

        var sigs = ParseErrorSignatures(lines);
        var patchFailures = ParsePatchFailures(lines);
        var frameWeights = new Dictionary<string, double>(StringComparer.Ordinal);  // Type.Method -> 加权分
        var frameBestDepth = new Dictionary<string, int>(StringComparer.Ordinal);  // 最靠栈顶出现在第几帧
        var frameSigs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var sig in sigs)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            // 只看栈顶前 6 帧：越深越像「加载管线」这种公共祖先；warning 的栈不如 exception 可信，权重降到四分之一
            var scale = sig.IsException ? 1.0 : 0.25;
            for (var i = 0; i < sig.Frames.Count && i < 6; i++)
            {
                var f = sig.Frames[i];
                if (IsEngineFrame(f.Type)) continue;
                var key = f.Type + "." + f.Method;
                if (!seen.Add(key)) continue;
                frameWeights[key] = frameWeights.GetValueOrDefault(key) + (40 - i * 6) * scale;
                if (!frameBestDepth.TryGetValue(key, out var d) || i < d) frameBestDepth[key] = i;
                if (!frameSigs.TryGetValue(key, out var list)) frameSigs[key] = list = new List<string>();
                list.Add(sig.Head);
            }
        }

        var cat = LoadoutCatalog.Build(r, version);
        var cacheDir = Path.Combine(LoadoutCatalog.StateDir(r), "harmony");
        var dlls = ActiveDlls(cat, version);
        var patchByDll = HarmonyMap.Batch(dlls.Select(d => d.Dll).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), cacheDir, version + "-v3");

        var byTarget = new Dictionary<string, Dictionary<string, (ModMeta Mod, int Patches, HashSet<string> Kinds)>>(StringComparer.Ordinal);
        foreach (var item in dlls)
        {
            if (!patchByDll.TryGetValue(item.Dll, out var entries) || entries.Count == 0) continue;
            foreach (var e in entries)
            {
                if (!byTarget.TryGetValue(e.Target, out var mods))
                {
                    mods = new Dictionary<string, (ModMeta, int, HashSet<string>)>(StringComparer.OrdinalIgnoreCase);
                    byTarget[e.Target] = mods;
                }
                var key = string.IsNullOrWhiteSpace(item.Mod.PackageId) ? item.Mod.Folder : item.Mod.PackageId;
                if (!mods.TryGetValue(key, out var cur)) cur = (item.Mod, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                mods[key] = (cur.Item1, cur.Item2 + 1, cur.Item3.Concat(e.Kinds).ToHashSet(StringComparer.OrdinalIgnoreCase));
            }
        }

        var byType = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in byTarget.Keys)
        {
            var dot = t.LastIndexOf('.');
            if (dot <= 0) continue;
            var type = t.Substring(0, dot);
            if (!byType.TryGetValue(type, out var list)) byType[type] = list = new List<string>();
            list.Add(t);
        }

        var hits = new List<(string Target, string Key, double Factor, Dictionary<string, (ModMeta Mod, int Patches, HashSet<string> Kinds)> Mods)>();
        var need = Math.Max(2, minMods);
        foreach (var kv in frameWeights)
        {
            var key = kv.Key;
            var dot = key.LastIndexOf('.');
            if (dot <= 0) continue;
            var type = key.Substring(0, dot);

            // 补的正是这个方法的：最可信
            if (byTarget.TryGetValue(key, out var exact) && exact.Count >= need)
                hits.Add((key, key, 1.0, exact));

            // 只补到同一个类型的别的方法：降权，而且只认栈顶两帧
            if (!byType.TryGetValue(type, out var targets)) continue;
            if (frameBestDepth.GetValueOrDefault(key, 99) > 2) continue;
            foreach (var t in targets)
            {
                if (t == key) continue;
                if (!byTarget.TryGetValue(t, out var mods) || mods.Count < need) continue;
                hits.Add((t, key, 0.35, mods));
            }
        }

        var suspectDtos = hits
            .GroupBy(h => h.Target, StringComparer.Ordinal)
            .Select(g =>
            {
                var mods = g.First().Mods;
                var keys = g.GroupBy(x => x.Key).Select(k => (Key: k.Key, Factor: k.Max(x => x.Factor))).ToList();
                var sigHeads = keys.SelectMany(k => frameSigs.GetValueOrDefault(k.Key) ?? new List<string>())
                                   .Distinct(StringComparer.Ordinal).ToList();
                // 同时出现在大半报错里的方法更像「公共祖先」而不是「出事那一行」，按出现比例压一压
                var specificity = sigs.Count > 0 ? Math.Max(0.15, 1.0 - (double)sigHeads.Count / sigs.Count) : 1.0;
                var score = (int)Math.Round((keys.Sum(k => frameWeights.GetValueOrDefault(k.Key) * k.Factor) + mods.Count * 2) * specificity);
                return new
                {
                    target = g.Key,
                    frames = keys.Select(k => k.Key).ToList(),
                    match = keys.All(k => k.Factor >= 1.0) ? "exact" : "sameType",
                    modCount = mods.Count,
                    patches = mods.Values.Sum(v => v.Patches),
                    kinds = mods.Values.SelectMany(v => v.Kinds).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToList(),
                    mods = mods.Values.OrderByDescending(v => v.Patches).Take(6).Select(v => new
                    {
                        mod = string.IsNullOrWhiteSpace(v.Mod.Name) ? v.Mod.Folder : v.Mod.Name,
                        packageId = v.Mod.PackageId,
                        patches = v.Patches,
                        kinds = v.Kinds.OrderBy(k => k, StringComparer.Ordinal).ToList()
                    }).ToList(),
                    signatures = sigHeads.Take(3).ToList(),
                    signatureCount = sigHeads.Count,
                    score
                };
            })
            .OrderByDescending(x => x.score)
            .ThenByDescending(x => x.modCount)
            .Take(Math.Clamp(top, 1, 50))
            .ToList();

        var modRollup = suspectDtos
            .SelectMany(s => s.mods.Select(m => (s.target, m.mod, m.packageId, s.score, s.signatureCount)))
            .GroupBy(x => (x.mod, x.packageId))
            .Select(g => new
            {
                mod = g.Key.mod,
                packageId = g.Key.packageId,
                targets = g.Select(x => x.target).Distinct(StringComparer.Ordinal).ToList(),
                signatures = g.Max(x => x.signatureCount),
                score = g.Sum(x => x.score)
            })
            .OrderByDescending(x => x.score)
            .Take(10)
            .ToList();

        var totalFrames = frameWeights.Count;
        var matchedFrames = hits.Select(h => h.Key).Distinct(StringComparer.Ordinal).Count();

        // RimArcho 的日志自己标了「这条报错是哪个模组的补丁引起（patch）/ 哪个模组在栈里（stack）」，比从补丁表反推准得多
        var nameById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in dlls)
        {
            var id = string.IsNullOrWhiteSpace(item.Mod.PackageId) ? item.Mod.Folder : item.Mod.PackageId;
            nameById[id] = string.IsNullOrWhiteSpace(item.Mod.Name) ? item.Mod.Folder : item.Mod.Name;
        }

        var attrMods = new Dictionary<string, (int Patch, int Stack, HashSet<int> Sigs)>(StringComparer.OrdinalIgnoreCase);
        var attrPairs = new Dictionary<(string Patch, string Stack), int>();
        for (var si = 0; si < sigs.Count; si++)
        {
            var sig = sigs[si];
            if (sig.Related.Count == 0) continue;
            foreach (var (id, role) in sig.Related)
            {
                if (!attrMods.TryGetValue(id, out var st)) st = (0, 0, new HashSet<int>());
                if (role.Equals("patch", StringComparison.OrdinalIgnoreCase)) st.Patch++;
                else if (role.Equals("stack", StringComparison.OrdinalIgnoreCase)) st.Stack++;
                st.Sigs.Add(si);
                attrMods[id] = st;
            }

            var patchIds = sig.Related.Where(x => x.Role.Equals("patch", StringComparison.OrdinalIgnoreCase))
                                      .Select(x => x.ModId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var stackIds = sig.Related.Where(x => x.Role.Equals("stack", StringComparison.OrdinalIgnoreCase))
                                      .Select(x => x.ModId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var p in patchIds)
                foreach (var s in stackIds)
                {
                    if (string.Equals(p, s, StringComparison.OrdinalIgnoreCase)) continue;
                    var k = (p, s);
                    attrPairs[k] = attrPairs.GetValueOrDefault(k) + 1;
                }
        }

        var attribution = attrMods
            .OrderByDescending(kv => kv.Value.Patch)
            .ThenByDescending(kv => kv.Value.Sigs.Count)
            .Take(Math.Clamp(top, 1, 50))
            .Select(kv => new
            {
                packageId = kv.Key,
                mod = nameById.GetValueOrDefault(kv.Key, kv.Key),
                asPatch = kv.Value.Patch,
                asStack = kv.Value.Stack,
                signatures = kv.Value.Sigs.Count
            })
            .ToList();

        var pairs = attrPairs
            .OrderByDescending(kv => kv.Value)
            .Take(10)
            .Select(kv => new
            {
                patch = nameById.GetValueOrDefault(kv.Key.Patch, kv.Key.Patch),
                patchId = kv.Key.Patch,
                stack = nameById.GetValueOrDefault(kv.Key.Stack, kv.Key.Stack),
                stackId = kv.Key.Stack,
                signatures = kv.Value
            })
            .ToList();

        // 栈里自带的 Harmony 标注（"- POSTFIX 模组: 目标 <- 补丁方法"）：这是日志里最硬的证据，
        // 比补丁表反推、甚至比 RimArcho 的 roles 都直接——它说的是「这条栈里确实有这个补丁」
        var annMods = new Dictionary<string, (HashSet<string> Kinds, Dictionary<string, int> Targets, HashSet<int> Sigs)>(StringComparer.OrdinalIgnoreCase);
        for (var si = 0; si < sigs.Count; si++)
        {
            foreach (var a in sigs[si].Annotated)
            {
                if (!annMods.TryGetValue(a.Mod, out var st))
                    st = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, int>(StringComparer.Ordinal), new HashSet<int>());
                st.Kinds.Add(a.Kind);
                st.Targets[a.Target] = st.Targets.GetValueOrDefault(a.Target) + 1;
                st.Sigs.Add(si);
                annMods[a.Mod] = st;
            }
        }

        var annotated = annMods
            .OrderByDescending(kv => kv.Value.Sigs.Count)
            .ThenByDescending(kv => kv.Value.Targets.Values.Sum())
            .Take(Math.Clamp(top, 1, 50))
            .Select(kv => new
            {
                mod = kv.Key,
                signatures = kv.Value.Sigs.Count,
                patches = kv.Value.Targets.Values.Sum(),
                kinds = kv.Value.Kinds.OrderBy(x => x, StringComparer.Ordinal).ToList(),
                targets = kv.Value.Targets.OrderByDescending(t => t.Value).Take(5)
                    .Select(t => new { target = t.Key, count = t.Value }).ToList()
            })
            .ToList();

        // 装补丁阶段就失败：从这里反查「谁在装」，再和补丁表比对「同一处还有谁在补」
        foreach (var pf in patchFailures)
        {
            foreach (var fr in pf.Frames)
            {
                if (IsEngineFrame(fr.Type)) continue;
                if (!TryResolveTypeOwner(fr.Type, dlls, out var owner, out var ownerName)) continue;
                pf.PatcherFrame = fr.Type;
                pf.PatcherMod = ownerName;
                pf.PatcherId = owner == null ? "" : (string.IsNullOrWhiteSpace(owner.PackageId) ? owner.Folder : owner.PackageId);
                break;
            }
            if (pf.PatcherFrame.Length == 0)
            {
                var first = pf.Frames.FirstOrDefault(f => !IsEngineFrame(f.Type));
                if (first != null)
                {
                    pf.PatcherFrame = first.Type;
                    pf.PatcherMod = first.Type.Split('.')[0];
                }
            }
        }

        // 补丁表只读得到 [HarmonyPatch] 特性写法，代码里手写 harmony.Patch(...) 的目标读不到（HarmonyMap 注释里写明的边界）。
        // 装补丁失败时日志只给目标方法名，于是按「方法名以字符串形式出现在哪些模组的 DLL 里」再捞一遍；
        // 「该模组另有名字带 Transpiler 的方法」只当旁证，输出里标 evidence 区分，别和补丁表混为一谈。
        var mentionCache = new Dictionary<string, List<(string Id, string Mod, string Dll, bool Transpiler)>>(StringComparer.Ordinal);
        List<(string Id, string Mod, string Dll, bool Transpiler)> MentionsOf(string target)
        {
            if (mentionCache.TryGetValue(target, out var cached)) return cached;
            var res = new List<(string, string, string, bool)>();
            var dot = target.LastIndexOf('.');
            var method = dot > 0 ? target[(dot + 1)..] : target;
            var typeName = dot > 0 ? target[..dot] : "";
            var typeDot = typeName.LastIndexOf('.');
            var typeSimple = typeDot >= 0 ? typeName[(typeDot + 1)..] : typeName;
            if (method.Length >= 3)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in dlls)
                {
                    // 只扫本来就在补丁表里的 DLL：一个 [HarmonyPatch] 都没有的模组，手写 Patch 的概率低，
                    // 不值得为它把整盘字节读一遍。
                    if (!patchByDll.TryGetValue(d.Dll, out var entries) || entries.Count == 0) continue;
                    var id = string.IsNullOrWhiteSpace(d.Mod.PackageId) ? d.Mod.Folder : d.Mod.PackageId;
                    if (!seen.Add(id)) continue;
                    byte[] bytes;
                    try { bytes = File.ReadAllBytes(d.Dll); }
                    catch { continue; }
                    if (!HarmonyMap.ContainsName(bytes, method, lenient: true)) continue;
                    var nm = string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name;
                    res.Add((id, nm, d.Dll, HarmonyMap.LooksLikeTranspilerOf(d.Dll, typeSimple)));
                }
            }
            mentionCache[target] = res;
            return res;
        }

        var patching = patchFailures
            .Select(pf =>
            {
                var peers = new List<(string Mod, string PackageId, List<string> Kinds, int Patches, string Evidence, bool LikelyTranspiler)>();
                if (byTarget.TryGetValue(pf.Target, out var modsHere))
                {
                    foreach (var kv in modsHere)
                    {
                        if (string.Equals(kv.Key, pf.PatcherId, StringComparison.OrdinalIgnoreCase)) continue;
                        var nm = string.IsNullOrWhiteSpace(kv.Value.Mod.Name) ? kv.Value.Mod.Folder : kv.Value.Mod.Name;
                        peers.Add((nm, kv.Key, kv.Value.Kinds.OrderBy(k => k, StringComparer.Ordinal).ToList(), kv.Value.Patches, "patch-table", false));
                    }
                }
                var conflict = pf.Kinds.Contains("transpiler") && peers.Any(p => p.Kinds.Contains("transpiler"));
                if (!conflict)
                {
                    foreach (var m in MentionsOf(pf.Target))
                    {
                        if (string.Equals(m.Id, pf.PatcherId, StringComparison.OrdinalIgnoreCase)) continue;
                        if (peers.Any(p => string.Equals(p.PackageId, m.Id, StringComparison.OrdinalIgnoreCase))) continue;
                        peers.Add((m.Mod, m.Id, new List<string>(), 0, "dll-strings", m.Transpiler));
                    }
                    conflict = pf.Kinds.Contains("transpiler") && peers.Any(p => p.Evidence == "dll-strings" && p.LikelyTranspiler);
                }
                peers = peers
                    .OrderByDescending(p => p.Evidence == "patch-table")
                    .ThenByDescending(p => p.LikelyTranspiler)
                    .ThenByDescending(p => p.Patches)
                    .Take(4).ToList();
                return new
                {
                    line = pf.Line,
                    target = pf.Target,
                    signature = pf.Signature,
                    kinds = pf.Kinds,
                    patcher = pf.PatcherMod,
                    patcherId = pf.PatcherId,
                    patcherFrame = pf.PatcherFrame,
                    errorType = pf.ErrorType,
                    error = pf.Error,
                    alsoPatchedBy = peers.Select(p => new
                    {
                        mod = p.Mod,
                        packageId = p.PackageId,
                        kinds = p.Kinds,
                        patches = p.Patches,
                        evidence = p.Evidence,
                        likelyTranspiler = p.LikelyTranspiler
                    }).ToList(),
                    transpilerConflict = conflict
                };
            })
            .OrderBy(x => x.line)
            .Take(Math.Clamp(top, 1, 50))
            .ToList();

        // 报错原文直接点名类型/程序集的，单独拎出来并落到模组上。
        // 「Could not load type 'X' from assembly 'Y'」可以直接拿 Y 去对已启用 DLL 的文件名；
        // 只有类型名（static constructor of X）时借这条报错自己的栈帧反查，比全盘扫元数据便宜得多。
        // 启用列表里找不到时再去全部模组（含停用）里找一遍——日志里这类错很常见是「它启用时留下的」。
        static string Norm(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }
        (string Name, string Id, string Dll, bool Active) FindByAssembly(string asm, bool activeOnly = false)
        {
            foreach (var d in dlls)
            {
                if (!Path.GetFileNameWithoutExtension(d.Dll).Equals(asm, StringComparison.OrdinalIgnoreCase)) continue;
                return (string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name,
                        string.IsNullOrWhiteSpace(d.Mod.PackageId) ? d.Mod.Folder : d.Mod.PackageId, d.Dll, true);
            }
            if (activeOnly) return ("", "", "", false);

            // 只翻「包名或目录名跟这个程序集名对得上」的模组，否则每次都要把整盘 DLL 读一遍。
            // 例：程序集 AlentuonsInterfaceDock ↔ 包名 Alentuon.InterfaceDock（去掉点和大小写后能对上）。
            var na = Norm(asm);
            var probe = na.Length >= 8 ? na.Substring(0, 8) : na;
            bool Maybe(string pkg, string folder)
            {
                var np = Norm(pkg);
                if (np.Length > 0 && (np.Contains(na) || na.Contains(np))) return true;
                // 程序集名和包名经常只差一个复数/后缀：AlentuonsInterfaceDock ↔ Alentuon.InterfaceDock
                if (np.Length >= probe.Length && np.StartsWith(probe, StringComparison.Ordinal)) return true;
                var probeP = np.Length >= 8 ? np.Substring(0, 8) : np;
                if (probeP.Length >= 6 && na.StartsWith(probeP, StringComparison.Ordinal)) return true;
                return Norm(folder).Contains(na);
            }
            (string, string, string, bool) Scan(string name, string pkg, string dir, bool active)
            {
                try
                {
                    foreach (var f in ModDlls(dir))
                        if (Path.GetFileNameWithoutExtension(f).Equals(asm, StringComparison.OrdinalIgnoreCase))
                            return (string.IsNullOrWhiteSpace(name) ? Path.GetFileName(dir) : name,
                                    string.IsNullOrWhiteSpace(pkg) ? Path.GetFileName(dir) : pkg, f, active);
                }
                catch { }
                return ("", "", "", false);
            }

            foreach (var m in cat.Mods)
            {
                if (m.Active || string.IsNullOrWhiteSpace(m.Dir) || !Directory.Exists(m.Dir)) continue;
                if (!Maybe(m.PackageId, m.Folder)) continue;
                var hit = Scan(m.Name, m.PackageId, m.Dir, false);
                if (hit.Item3.Length > 0) return hit;
            }

            // 工坊的模组不在 cat.Mods 里，得单独查索引
            try
            {
                foreach (var w in WorkshopIndex.Get(cat.Root).Mods)
                {
                    if (string.IsNullOrWhiteSpace(w.Dir) || !Directory.Exists(w.Dir)) continue;
                    if (!Maybe(w.PackageId, w.Folder)) continue;
                    var hit = Scan(w.Name, w.PackageId, w.Dir, cat.ActiveIds.Contains(w.PackageId, StringComparer.OrdinalIgnoreCase));
                    if (hit.Item3.Length > 0) return hit;
                }
            }
            catch { }
            return ("", "", "", false);
        }

        var typeFailures = new List<TypeFailure>();
        foreach (var s in sigs)
        {
            var tf = TypeFailure.Parse(s.Head);
            if (tf == null) continue;
            var (mod, id, dll, active) = ("", "", "", false);
            if (tf.Assembly.Length > 0) (mod, id, dll, active) = FindByAssembly(tf.Assembly);
            // 没有程序集名（static constructor of X）时，拿类型名的第一段当程序集名猜一次
            if (dll.Length == 0 && tf.Type.Length > 0)
                (mod, id, dll, active) = FindByAssembly(tf.Type.Split('.')[0]);
            if (dll.Length == 0)
            {
                foreach (var fr in s.Frames)
                {
                    if (IsEngineFrame(fr.Type)) continue;
                    if (!TryResolveTypeOwner(fr.Type, dlls, out var owner, out _) || owner == null) continue;
                    (mod, id, dll, active) = FindByAssembly(fr.Type.Split('.')[0]);
                    if (dll.Length == 0) { mod = string.IsNullOrWhiteSpace(owner.Name) ? owner.Folder : owner.Name; active = true; }
                    break;
                }
            }
            tf.Mod = mod;
            tf.PackageId = id;
            tf.Dll = dll;
            tf.Enabled = active;
            // 只有全名（带命名空间）才去查 DLL 里有没有这个类型：日志里 method 字段常只写类名，
            // 拿类名去比全名会得出「DLL 里没有」这种假阴性。
            if (dll.Length > 0 && tf.Type.IndexOf('.') > 0) tf.TypePresent = HarmonyMap.HasType(dll, tf.Type);
            var same = typeFailures.FirstOrDefault(x => x.Kind == tf.Kind && x.Type == tf.Type && x.Assembly == tf.Assembly);
            if (same != null) { same.Count++; continue; }
            tf.Count = 1;
            typeFailures.Add(tf);
        }

        // Harmony 自己抛的那几条：IL 非法、参数绑定不上、目标方法不存在。
        // 落点靠日志里点名的那两个全名：补丁类（patch static X::Y）或外层抛错的类（静态构造 / mod 类）。
        // 先按「命名空间根 = 程序集文件名」对，对不上再退到「短类型名在 DLL 字节里出现」的旁证。
        var harmonyFailures = new List<HarmonyFailure>();
        var pendingTypes = new Dictionary<string, (string Mod, string Id, string Dll, bool Active)>(StringComparer.Ordinal);
        var patchMentioners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var hf in ParseHarmonyFailures(lines))
        {
            var same = harmonyFailures.FirstOrDefault(x => x.Key == hf.Key);
            if (same != null) { same.Count++; continue; }

            var probe = hf.PatchType.Length > 0 ? hf.PatchType : hf.Owner;
            if (probe.Length > 0)
            {
                var (mod, id, dll, active) = FindByAssembly(probe.Split('.')[0]);
                if (dll.Length == 0 && hf.Owner.Length > 0 && !string.Equals(hf.Owner, probe, StringComparison.Ordinal))
                    (mod, id, dll, active) = FindByAssembly(hf.Owner.Split('.')[0]);
                if (dll.Length == 0 && hf.Owner.Length > 0)
                {
                    // 只剩模组自己打的标签（[TeamBuilders] / [MICVCHAN/staticctor]）时，按名字找一次：
                    // 这类标签不是类型名，对不上程序集文件名，只能跟模组名/目录名比。
                    var label = hf.Owner.Split('/', ':', ']').FirstOrDefault() ?? "";
                    label = Norm(label);
                    if (label.Length >= 3)
                    {
                        foreach (var d in dlls)
                        {
                            var nm = Norm(string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name);
                            if (!nm.Contains(label)) continue;
                            (mod, id, dll, active) = (string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name,
                                                      string.IsNullOrWhiteSpace(d.Mod.PackageId) ? d.Mod.Folder : d.Mod.PackageId,
                                                      d.Dll, true);
                            break;
                        }
                    }
                }
                if (dll.Length == 0 && hf.PatchType.Length > 0)
                {
                    // 程序集名跟命名空间对不上时（很常见），拿补丁类的短名去 DLL 里找一次。
                    // 类型名在元数据的 #Strings 堆里不带命名空间，所以只能按短名找。
                    // 光「出现这个名字」不够：兼容补丁、日志代码里也会抄这个名字，
                    // 必须那个 DLL 真的定义了该类型，才算落在它身上。
                    var shortName = hf.PatchType.Substring(hf.PatchType.LastIndexOf('.') + 1);
                    if (shortName.Length >= 6)
                    {
                        if (!pendingTypes.ContainsKey(shortName))
                        {
                            var all = HarmonyMap.FindAllInMods(dlls.Select(d => (d.Dll, d.Dll)).ToList(), new[] { shortName });
                            (string Mod, string Id, string Dll, bool Active) best = ("", "", "", false);
                            var mentioners = new List<string>();
                            foreach (var cand in all.GetValueOrDefault(shortName) ?? new List<string>())
                            {
                                var hit = dlls.FirstOrDefault(d => string.Equals(d.Dll, cand, StringComparison.OrdinalIgnoreCase));
                                if (hit.Mod == null) continue;
                                mentioners.Add(string.IsNullOrWhiteSpace(hit.Mod.Name) ? hit.Mod.Folder : hit.Mod.Name);
                                if (best.Dll.Length == 0 && HarmonyMap.HasType(cand, hf.PatchType))
                                    best = (string.IsNullOrWhiteSpace(hit.Mod.Name) ? hit.Mod.Folder : hit.Mod.Name,
                                            string.IsNullOrWhiteSpace(hit.Mod.PackageId) ? hit.Mod.Folder : hit.Mod.PackageId,
                                            hit.Dll, true);
                            }
                            pendingTypes[shortName] = best;
                            if (best.Dll.Length == 0 && mentioners.Count > 0)
                                patchMentioners[shortName] = mentioners.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        }
                        if (pendingTypes.TryGetValue(shortName, out var pt)) (mod, id, dll, active) = pt;
                        // 没有 DLL 定义这个类型：报名字，但不诬赖「只是提到过它」的模组
                        if (dll.Length == 0 && patchMentioners.TryGetValue(shortName, out var memo))
                            hf.MentionedBy = memo;
                    }
                }
                hf.Mod = mod;
                hf.PackageId = id;
                hf.Dll = dll;
                hf.Enabled = active;
            }
            hf.Count = 1;
            harmonyFailures.Add(hf);
        }

        // 报错原文本身经常已经点名了模组/类型（TypeLoadException 会带程序集名），先摆出来。
        // 分组键不用原文前 160 字：同一条因果链在日志里往往有三四种写法（外层包装 + 两条内层文案），
        // 按原文分组会把 42 次拆成 14/14/14。改用「异常类型 + 第一个引号里的对象」做根因键，
        // 具体措辞留在 variants / examples 里，一条都不丢。
        var topErrors = sigs
            .GroupBy(s => RootKey(s.Head), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var shapes = g.GroupBy(x => x.Head, StringComparer.Ordinal)
                    .OrderByDescending(x => x.Count())
                    .ThenByDescending(x => x.Key.Length)
                    .ToList();
                return new
                {
                    head = TrimToWord(shapes[0].Key, 160),
                    count = g.Count(),
                    exception = g.Any(x => x.IsException),
                    variants = shapes.Count,
                    examples = shapes.Skip(1).Take(2).Select(x => Brief(x.Key, 90)).ToList()
                };
            })
            .OrderByDescending(x => x.exception)
            .ThenByDescending(x => x.count)
            .ToList();

        // 展示条数只由 top 决定：以前这里硬夹 5 条，传 top=20 也只出 5 行。
        // 真正有多少组仍然报出来（errorGroups），免得「看到 5 条就以为只有 5 组」。
        var errorGroups = topErrors.Count;
        var shownErrors = topErrors.Take(Math.Clamp(top, 1, 50)).ToList();

        var next = new List<string>();
        var topPatcher = attribution.FirstOrDefault(a => a.asPatch > 0);
        var topStacker = attribution.OrderByDescending(a => a.asStack).FirstOrDefault(a => a.asStack > 0);
        var patchVerdict = "";
        if (patching.Count > 0)
        {
            var p = patching[0];
            var rivals = p.alsoPatchedBy.Where(x => x.kinds.Contains("transpiler") || x.likelyTranspiler).ToList();
            var byString = rivals.Any(x => x.evidence == "dll-strings");
            patchVerdict = $"补丁安装阶段就失败：{p.patcher} 在给 {p.target} 装 {string.Join("/", p.kinds)} 时报 {p.errorType}"
                + (p.transpilerConflict ? $"，同一处 {string.Join("、", rivals.Select(x => x.mod))} 也在补 transpiler" + (byString ? "（据 DLL 字符串推断）" : "") : "");
        }

        if (sigs.Count == 0 && patching.Count == 0)
            next.Add("这份日志里没有报错：要么一切正常，要么读错了文件（用 list_logs 确认哪份是最新的）。");
        else if (patching.Count > 0)
        {
            var p = patching[0];
            next.Add($"这不是运行时抛出来的错，而是补丁装进去的时候方法体就不合法：日志写着 {p.patcher} 在给 {p.target} 装 {string.Join("/", p.kinds)}，装的过程中就 {p.errorType}" + (p.error.Length > 0 ? $"（{p.error}）" : "") + "。");
            var rivals = p.alsoPatchedBy.Where(x => x.kinds.Contains("transpiler") || x.likelyTranspiler).ToList();
            if (p.transpilerConflict)
            {
                var byTable = rivals.Where(x => x.evidence == "patch-table").Select(x => x.mod).ToList();
                var byString = rivals.Where(x => x.evidence == "dll-strings").Select(x => x.mod).ToList();
                var who = byTable.Count > 0
                    ? $"补丁表里 {string.Join("、", byTable)} 也在写 transpiler"
                    : $"补丁表里读不到它（它在代码里手写 harmony.Patch 注册，特性扫不到），但 {string.Join("、", byString)} 的 DLL 里有这个方法名，而且它有一个挂在「名字带目标类型名」的类上、名叫 Transpiler 的方法";
                next.Add($"{who}。两个 transpiler 都假设「我拿到的是原版 IL」，谁后装谁就把对方塞进去的指令喂错类型。先停一个跑一次确认是这一对；两边都要留，只能改其中一个的匹配条件，或者用它自己的设置开关把这条补丁关掉。");
                if (byString.Count > 0)
                    next.Add("这份名单是按「方法名出现在哪些 DLL 的字符串里」倒推的，不是补丁表给的：能说明「这个模组的程序集里提到了这个方法」，不能证明它一定装在自己的 transpiler 里，停用一次才算定案。");
                var loose2 = p.alsoPatchedBy.Where(x => x.evidence == "dll-strings" && !x.likelyTranspiler).Select(x => x.mod).ToList();
                if (loose2.Count > 0)
                    next.Add($"另外 {string.Join("、", loose2)} 的 DLL 里也出现了这个方法名，但找不到对应的 Transpiler 方法——多半只是调用或读取，别一起停。");
            }
            else
            {
                next.Add($"补丁表里没有别人补 {p.target}（或者补它的人这次没启用），先怀疑它自己的 transpiler 没跟上 1.7：看它有没有新版本，没有就停掉它跑一次，确认这条报错消失。");
                var loose = p.alsoPatchedBy.Where(x => x.evidence == "dll-strings" && !x.likelyTranspiler).Select(x => x.mod).ToList();
                if (loose.Count > 0)
                    next.Add($"另外 {string.Join("、", loose)} 的 DLL 里也出现了这个方法名，但它没有 Transpiler 方法——可能只是调用或读取，不足以认定抢同一个补丁，别当结论用。");
            }
            next.Add("注意这类报错的后果是「该方法从此不可调用」——不是警告，是每次走到那段逻辑都会再抛一次。");
        }
        else if (annotated.Count > 0)
        {
            var a0 = annotated[0];
            next.Add($"日志栈里直接就写着补丁：{a0.mod} 在 {a0.targets[0].target} 上做了 {string.Join("/", a0.kinds)}（{a0.signatures} 条报错里出现过）。先停它跑一次，或换它上一个版本再看——这比按补丁重叠猜更接近真相。");
            next.Add("标注只说明「这条栈里确实有这个补丁」，证明它参与了这条路，不证明它写错了；停掉之后报错消失，才算定案。");
        }
        else if (topPatcher != null)
        {
            next.Add($"日志把 {topPatcher.mod} 标成了补丁方（{topPatcher.asPatch} 条报错的栈里出现过它补的方法）：先查它有没有新版本、有没有和别的模组抢同一处补丁；这只说明「它补的地方正好在栈上」，不等于它一定写错。");
            if (topStacker != null && !string.Equals(topStacker.mod, topPatcher.mod, StringComparison.OrdinalIgnoreCase))
                next.Add($"栈里最常出现的是 {topStacker.mod}（{topStacker.asStack} 条），它是「被补的对象」还是「路过」还需要用 patch_overlap 看一眼。");
        }
        else if (suspectDtos.Count == 0)
            next.Add(errorGroups > 0
                ? $"报错栈里没有落在「被两个以上模组补过」的方法上，那几条报错说的是：{string.Join("；", shownErrors.Take(2).Select(h => $"{Brief(h.head)}（{h.count} 条）"))}——更像单个模组的自身 bug 或缺 Def/贴图，按这两句里的类型名和程序集名直接找模组，或用 log_summary / check_assets。"
                : "报错栈里没有落在「被两个以上模组补过」的方法上：更可能是单个模组的自身 bug、缺 Def 或贴图，改用 log_summary 看归因、check_assets 查缺图。");
        else
        {
            var names = modRollup.Take(2).Select(m => m.mod).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (names.Count > 0)
                next.Add($"先验证 {string.Join(" 和 ", names)}：单独停一个跑一次，两个都停跑一次——两步就能分清是它们之一、还是组合才炸。");
            next.Add("候选只是「栈落在了被多人补过的方法上」，不等于补丁写错；确认是哪个之后再去看那个模组有没有更新或已知兼容问题。");
        }

        var typeHints = TypeFailureHints(typeFailures);
        if (patching.Count == 0 && typeHints.Count > 0) next.InsertRange(0, typeHints);
        var harmonyHints = HarmonyFailureHints(harmonyFailures);
        // Harmony 建包装方法失败是「补丁类 + 目标方法」都点名的硬证据，和「Error during patching」不是同一起事故，
        // 所以即使已有安装失败，也照样列出来（放在后面，不抢第一条的位置）。
        if (harmonyHints.Count > 0)
        {
            if (patching.Count > 0) next.AddRange(harmonyHints);
            else next.InsertRange(0, harmonyHints);
        }

        // 被 top 截断时说清楚「还有多少没列出来」，否则很容易把「列了 10 组」当成「只有 10 组」。
        if (errorGroups > shownErrors.Count)
            next.Add($"这份日志的报错共归成 {errorGroups} 组，上面只列了前 {shownErrors.Count} 组；要看全就调大 top（上限 50）。");
        if (typeFailures.Count > Math.Clamp(top, 1, 50))
            next.Add($"类型加载失败共 {typeFailures.Count} 组，同样只列了前 {Math.Clamp(top, 1, 50)} 组。");

        return Json(new
        {
            log = new
            {
                path = logPath,
                bytes = info.Length,
                modified = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                source = resolved?.Source,
                lines = lines.Count,
                format = lines.Any(x => x.TrimStart().StartsWith("{", StringComparison.Ordinal)) ? "json-lines" : "text"
            },
            errors = sigs.Count,
            frames = totalFrames,
            framesPatched = matchedFrames,
            patching,
            typeFailureGroups = typeFailures.Count,
            typeFailures = typeFailures.Take(Math.Clamp(top, 1, 50)).Select(t => new
            {
                kind = t.Kind,
                type = t.Type,
                assembly = t.Assembly,
                count = t.Count,
                mod = t.Mod,
                packageId = t.PackageId,
                dll = t.Dll,
                enabled = t.Enabled,
                typePresent = t.TypePresent
            }).ToList(),
            harmonyFailureGroups = harmonyFailures.Count,
            harmonySkipped = harmonyFailures.Count(h => h.Kind == "skipped"),
            harmonyFailures = harmonyFailures
                .OrderByDescending(h => h.Count)
                .Take(Math.Clamp(top, 1, 50))
                .Select(h => new
                {
                    kind = h.Kind,
                    target = h.Target,
                    signature = h.Signature,
                    patch = h.PatchType.Length > 0 ? h.PatchType + "." + h.PatchMethod : "",
                    owner = h.Owner,
                    reason = h.Reason,
                    count = h.Count,
                    mod = h.Mod,
                    packageId = h.PackageId,
                    dll = h.Dll,
                    enabled = h.Enabled,
                    mentionedBy = h.MentionedBy
                }).ToList(),
            suspects = suspectDtos,
            mods = modRollup,
            annotated,
            attribution,
            errorGroups,
            topErrors = shownErrors,
            pairs,
            verdict = patching.Count > 0
                ? patchVerdict
                : sigs.Count == 0
                ? "日志里没有报错"
                : annotated.Count > 0
                    ? $"日志栈里直接标了补丁：{string.Join("、", annotated.Take(3).Select(a => a.mod))}；最常见的是 {annotated[0].mod} 在 {annotated[0].targets[0].target} 上的 {string.Join("/", annotated[0].kinds)}"
                : topPatcher != null
                    ? $"{topPatcher.mod} 在 {topPatcher.asPatch} 条报错里被标成补丁方，栈里最常出现的是 {topStacker?.mod ?? "（未标注）"}"
                    : topStacker != null
                        ? $"日志没有标出抛出方，但 {topStacker.mod} 出现在 {topStacker.signatures} 条报错的栈里"
                        : suspectDtos.Count == 0
                            ? "报错和「多人补同一处」对不上，别从补丁重叠入手"
                            : $"{suspectDtos.Count} 个方法既出现在报错栈里、又被多个模组补过；最可能是 {suspectDtos[0].target} 这一处",
            next,
            elapsedMs = sw.ElapsedMilliseconds,
            note = $"读的是 {Path.GetFileName(logPath)}，解析了 {sigs.Count} 条报错、{totalFrames} 个非引擎栈帧，其中 {matchedFrames} 个能在补丁表里找到；{patchFailures.Count} 条是补丁安装阶段就失败，{attrMods.Count} 个模组在日志里被直接标注，{annotated.Count} 个模组的补丁在栈里被点名。可信度：patching（装补丁时就炸，日志直说谁在装）> annotated（栈里明写）> attribution（RimArcho 的 roles）> suspects（按补丁重叠反推）。"
        });
    }

    // ────────────────────────────── 自检 ──────────────────────────────

    [McpServerTool(Name = "doctor", ReadOnly = true, Idempotent = true),
     Description("自检：第一次用时最容易踩的几件事一次查完——RIMWORLD_ROOT 最后解析到哪、版本目录与 Data 在不在、Mods 与工坊各认到多少个模组、存档目录与最新存档、日志找不找得到（哪一份会被 suspect 读）、_State 缓存能不能写、手上这个 exe 是自包含单文件还是需要装 .NET。返回 ok / warn / fail 和下一步。只读，不写任何游戏文件。")]
    public static string Doctor(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var sw = Stopwatch.StartNew();
        var checks = new List<object>();
        var next = new List<string>();
        var fails = 0;
        var warns = 0;

        void Add(string name, string level, string detail, string? hint = null)
        {
            checks.Add(new { name, level, ok = level == "ok", detail });
            if (level == "fail") fails++;
            else if (level == "warn") warns++;
            if (!string.IsNullOrWhiteSpace(hint)) next.Add(hint!);
        }

        string r;
        try { r = Root(root); }
        catch (Exception ex)
        {
            return Json(new
            {
                level = "fail",
                checks = new[] { new { name = "root", level = "fail", ok = false, detail = ex.Message } },
                next = new[] { "先告诉服务游戏装在哪：把环境变量 RIMWORLD_ROOT 指向游戏根目录（含 1.7/ 与 RimWorldWin64.exe 的那一层），重启客户端后再调 doctor。" },
                elapsedMs = sw.ElapsedMilliseconds
            });
        }

        Add("root", Directory.Exists(r) ? "ok" : "fail", r,
            Directory.Exists(r) ? null : "RIMWORLD_ROOT 指向的不是目录。改成游戏根目录（例如 E:\\RimWorld）；客户端里改完要重启，服务启动时才读这个变量。");

        var verDir = Path.Combine(r, version);
        var dataDir = Path.Combine(verDir, "Data");
        var verOk = Directory.Exists(verDir);
        Add("version", verOk ? "ok" : (Directory.Exists(r) ? "fail" : "warn"),
            verOk ? $"{verDir}（Data {(Directory.Exists(dataDir) ? "在" : "缺")}）" : $"没有 {verDir}",
            verOk ? null : "版本目录不存在：换成实际存在的目录名（1.7 / 1.6）再调；list_mods 能看出认到的是哪一套。");

        var modsDir = Path.Combine(verDir, "Mods");
        var modsDirOk = Directory.Exists(modsDir);
        var modsSubdirs = -1;
        if (modsDirOk)
        {
            try { modsSubdirs = Directory.EnumerateDirectories(modsDir).Count(); } catch { modsSubdirs = -1; }
        }
        Add("mods_dir", modsDirOk && modsSubdirs >= 0 ? "ok" : "warn",
            !modsDirOk ? $"没有 {modsDir}"
                : modsSubdirs < 0 ? $"{modsDir}（目录在，但读不了：权限或占用）"
                : $"{modsDir}，{modsSubdirs} 个子目录",
            modsDirOk ? null : "版本 Mods 目录不存在：模组可能全在工坊目录，或者这套安装把 Mods 放在别处。");

        try
        {
            var cat = LoadoutCatalog.Build(r, version);
            var active = cat.Mods.Count(m => m.Active);
            var bySource = cat.Mods.GroupBy(m => m.Source ?? "mods_dir")
                                   .Select(g => $"{g.Key}={g.Count()}");
            Add("catalog", cat.Mods.Count > 0 ? "ok" : "fail",
                $"认出 {cat.Mods.Count} 个模组（启用 {active} 个），来源 {string.Join("、", bySource)}",
                cat.Mods.Count > 0 ? null : "一个模组都没认到：确认 root / version 指对了，并且每个模组目录里有 About/About.xml。");

            var saves = Path.Combine(LoadoutCatalog.GameDataDir(r, version), "Saves");
            var saveFiles = Directory.Exists(saves)
                ? Directory.EnumerateFiles(saves, "*.rws").Select(p => new FileInfo(p)).OrderByDescending(f => f.LastWriteTime).ToList()
                : new List<FileInfo>();
            Add("saves", saveFiles.Count > 0 ? "ok" : "warn",
                saveFiles.Count > 0 ? $"{saveFiles.Count} 个 .rws，最新 {saveFiles[0].Name}（{saveFiles[0].LastWriteTime:yyyy-MM-dd HH:mm}）" : $"没有存档：{saves}",
                saveFiles.Count > 0 ? null : "存档目录是空的：先进游戏存一次；如果明明有存档，说明 root 指错了。");

            var logPath = ResolveSuspectLog(r, version, null);
            Add("logs", logPath != null ? "ok" : "warn",
                logPath != null ? $"{logPath}（{new FileInfo(logPath).LastWriteTime:yyyy-MM-dd HH:mm}）" : "没找到 Player.log / ArchoMonitor.log / RimDoctor 日志",
                logPath != null ? null : "还没有日志可读：先让游戏跑到出问题，suspect 才有东西可查。");
        }
        catch (Exception ex)
        {
            Add("catalog", "fail", $"{ex.GetType().Name}: {ex.Message}",
                "读模组清单时抛了异常：这是工具本身的问题，把这段原文连同 root 路径贴进 issue。");
        }

        var stateDir = LoadoutCatalog.StateDir(r);
        try
        {
            Directory.CreateDirectory(stateDir);
            var probe = Path.Combine(stateDir, ".doctor-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            Add("cache", "ok", stateDir);
        }
        catch (Exception ex)
        {
            Add("cache", "warn", $"{stateDir}：{ex.GetType().Name}",
                "缓存目录写不进去：patch_overlap / suspect 每次都重扫，会慢但没有功能损失；顺手修一下目录权限更好。");
        }

        var exe = Environment.ProcessPath ?? "";
        // 单文件发布时同目录没有同名 .dll；用文件存在性判断，别碰 Assembly.Location（单文件下恒为空，IL3000）
        var singleFile = !File.Exists(Path.Combine(AppContext.BaseDirectory, "RimworldLoadoutServer.dll"));
        Add("runtime", "ok",
            $".NET {Environment.Version}，{(singleFile ? "自包含单文件（目标机不需要装 .NET）" : "框架依赖（目标机要先装 .NET 10）")}",
            singleFile ? null : "这份是框架依赖版：别人拿到要先装 .NET 10。免安装就用 dist/ 里的自包含单文件包。");

        var level = fails > 0 ? "fail" : warns > 0 ? "warn" : "ok";
        if (level == "ok")
            next.Insert(0, "环境没问题：接着跑 full_check(version) 看这台机器有没有事，再用 emit_client_config 把三个服务接进客户端。");

        return Json(new
        {
            level,
            root = r,
            version,
            exe,
            checks,
            next,
            elapsedMs = sw.ElapsedMilliseconds
        });
    }
    private sealed class Frame
    {
        public string Type = "";
        public string Method = "";
    }

    /// <summary>
    /// 报错原文直接点名「某个类型/某个程序集加载不了」的那几条。它不经过补丁栈，
    /// 按「栈里谁在补」的口径永远看不见，但经常就是游戏起不来的直接原因。
    /// </summary>
    private sealed class TypeFailure
    {
        public string Kind = "";        // type-load / static-ctor / mod-error
        public string Type = "";
        public string Assembly = "";
        public int Count;
        public string Mod = "";
        public string PackageId = "";
        public string Dll = "";
        public bool? TypePresent;       // DLL 里到底有没有这个类型；null 表示没查到 DLL
        public bool Enabled;            // 这个模组当前在启用列表里吗（false 往往说明这条报错是它停用前留下的）

        public static TypeFailure? Parse(string head)
        {
            var m = System.Text.RegularExpressions.Regex.Match(head,
                @"Could not load type '([^']+)' from assembly '([^,']+)");
            if (m.Success) return new TypeFailure { Kind = "type-load", Type = m.Groups[1].Value, Assembly = m.Groups[2].Value };

            m = System.Text.RegularExpressions.Regex.Match(head, @"^Error in static constructor of ([^:]+):");
            if (m.Success) return new TypeFailure { Kind = "static-ctor", Type = m.Groups[1].Value.Trim() };

            m = System.Text.RegularExpressions.Regex.Match(head, @"^Error in ([^,]+), assembly name: ([^,]+), method: ([^:]+):");
            if (m.Success) return new TypeFailure { Kind = "mod-error", Type = m.Groups[3].Value.Trim(), Assembly = m.Groups[2].Value.Trim() };

            return null;
        }
    }

    /// <summary>
    /// Harmony 在建「包装方法」时就抛的那几条：目标找到了，但生成的 IL 非法、参数绑定对不上，
    /// 或者目标方法干脆没找到。这一类不是「运行时炸的 NRE」——装补丁那一刻就抛 HarmonyException，
    /// 栈里全是 0Harmony 与 CLR 基础设施，按「谁在补这个方法」完全推不出人。
    /// 好在日志句式里常常直接写了补丁类（patch static X::Y），这比栈干净得多。
    /// </summary>
    private sealed class HarmonyFailure
    {
        public string Kind = "";        // il-invalid / binding / target-undefined / patching
        public string Target = "";      // 被补的方法（Verse.Log.Error）；日志写 null 时为空
        public string Signature = "";
        public string PatchType = "";   // 补丁类全名
        public string PatchMethod = "";
        public string Owner = "";       // 外层：哪个类的静态构造 / 哪个 mod 类实例化时炸的
        public string Reason = "";
        public int Count = 1;
        public string Mod = "", PackageId = "", Dll = "";
        public bool Enabled;
        /// <summary>补丁类没在任何 DLL 里定义时，只是「提到过这个名字」的模组——不能算它头上。</summary>
        public List<string> MentionedBy = new();

        public string Key => string.Join("|", Kind, Target, PatchType, PatchMethod, Owner, Reason);
    }

    /// <summary>
    /// 把「类型/程序集加载不了」翻译成能动手的一句话。只在没有补丁安装失败时调用——
    /// 那条更硬，先说话。
    /// </summary>
    private static List<string> TypeFailureHints(List<TypeFailure> failures)
    {
        var hints = new List<string>();
        foreach (var t in failures.Where(x => x.Kind == "type-load").Take(2))
        {
            if (t.Mod.Length > 0 && !t.Enabled)
                hints.Add($"日志说加载不到类型 {t.Type}（程序集 {t.Assembly}，{t.Count} 条），对应的是 {t.Mod}（{Path.GetFileName(t.Dll)}），但它现在不在启用列表里——这条很可能是它停用前留下的，先确认它是不是已经不在这次的模组清单里了。");
            else if (t.TypePresent == false && t.Mod.Length > 0)
                hints.Add($"「加载不到类型」这条是硬的：{t.Mod} 的 DLL 里根本没有 {t.Type}（日志点名程序集 {t.Assembly}，本机对应 {Path.GetFileName(t.Dll)}，{t.Count} 条）。要么它编的是别的游戏版本，要么它依赖的类型在 1.7 里没了——先看它有没有 1.7 版本，没有就停用它跑一次。");
            else if (t.TypePresent == true && t.Mod.Length > 0)
                hints.Add($"{t.Type} 在 {t.Mod} 的 DLL 里其实存在（{t.Count} 条报错都指向它），说明挂掉的是它依赖的别的东西：TypeLoadException 只点名链条上的第一个，按程序集 {t.Assembly} 和它依赖的模组一起看。");
            else
                hints.Add($"日志说加载不到类型 {t.Type}（程序集 {t.Assembly}，{t.Count} 条），本机所有模组里都没找到这个 DLL——要么这个模组已经被删了，要么存档里还引用着它。");
        }
        foreach (var t in failures.Where(x => x.Kind != "type-load").Take(1))
        {
            var who = t.Mod.Length > 0 ? t.Mod : (t.Assembly.Length > 0 ? $"程序集 {t.Assembly}" : "（未认出归属）");
            if (t.Mod.Length > 0 && !t.Enabled)
                hints.Add($"「{t.Type}」在 {t.Mod} 里，但这个模组现在不在启用列表里——这条报错是它停用前留下的，别拿它当当前的故障。");
            else
                hints.Add(t.Kind == "static-ctor"
                    ? $"「静态构造就炸」：{who} 的 {t.Type} 在类型初始化阶段抛异常（{t.Count} 条）。这种错几乎总是它依赖的 Def/程序集先出了问题，真正的原因常在它前面几条日志里。"
                    : $"{who} 报错说 {t.Type} 这个方法找不到（{t.Count} 条）：通常是它针对旧版本 API 编译，1.7 里那个签名变了。");
        }
        return hints;
    }

    /// <summary>
    /// 把「Harmony 建包装方法失败」翻译成能动手的一句话。三种情况的处置完全不同：
    /// IL 非法是「它把方法体写坏了」，绑定错是「它记的类型不对」，目标不存在是「它找的方法 1.7 里没了」。
    /// </summary>
    private static List<string> HarmonyFailureHints(List<HarmonyFailure> failures)
    {
        var hints = new List<string>();
        foreach (var h in failures.Where(x => x.Kind != "skipped").OrderByDescending(x => x.Count).Take(3))
        {
            var who = h.Mod.Length > 0
                ? h.Mod + (h.Enabled ? "" : "（已停用）")
                : (h.Owner.Length > 0 ? $"（模组未认出，日志点名 {h.Owner}）" : "（模组未认出）");
            var patch = h.PatchType.Length > 0 ? $"{h.PatchType}.{h.PatchMethod}" : "";
            var what = patch.Length > 0 ? patch : (h.Owner.Length > 0 ? h.Owner : "这条补丁");
            var mention = h.MentionedBy.Count > 0
                ? $"补丁类 {h.PatchType} 没在任何已启用模组的 DLL 里定义；{string.Join("、", h.MentionedBy.Take(2))} 的 DLL 里只出现了这个名字，不能算它头上。"
                : "";
            switch (h.Kind)
            {
                case "il-invalid":
                    hints.Add($"{who} 在装补丁时就把方法体写坏了：{(h.Target.Length > 0 ? h.Target : "目标方法")} 生成后 CLR 报 invalid program（{h.Reason.TrimEnd('.', ' ')}，{h.Count} 条）。这一步就失败，之后每次调用都还会再抛；不是运行期 NRE，停掉这一个模组跑一次就能确认。{mention}");
                    break;
                case "binding":
                    hints.Add($"{who} 的补丁参数签名对不上：{what} 想要 {h.Target}，但{h.Reason}（{h.Count} 条）。这是按旧版 API 编译留下的，升级模组，否则只能停用。{mention}");
                    break;
                case "target-undefined":
                    hints.Add($"{who} 的目标方法在 1.7 里不存在：{what}{(h.Target.Length > 0 ? $" 指向 {h.Target}" : " 的 TargetMethod() 返回了 null")}（{h.Count} 条）。方法签名在 1.7 里改过就没法自动对上，找有没有新版本。{mention}");
                    break;
                default:
                    hints.Add($"{who} 的补丁安装抛了 HarmonyException（{h.Count} 条）：{h.Reason}。这是装补丁阶段的失败，先看它有没有 1.7 版本。{mention}");
                    break;
            }
        }
        return hints;
    }

    private sealed class Sig
    {
        public string Head = "";
        public bool IsException;   // 真的抛异常（而不是加载期警告），警告的栈参考价值低
        public List<Frame> Frames = new();
        public List<(string ModId, string Role)> Related = new();   // 日志自己标的：哪个模组在补（patch）、哪个模组在栈里（stack）
        public List<(string Kind, string Mod, string Target, string Patch)> Annotated = new();   // 栈里带的 Harmony 标注：- POSTFIX 模组: 目标 <- 补丁方法
    }

    /// <summary>
    /// 「装补丁的时候就失败」这件事，日志自己写得比运行时报错清楚得多：
    /// Error during patching R.Type :: Sig with: pre | post: X | trans: Y
    /// 后面紧跟的栈里还坐着「是谁在装」（例如 AlienRace.AlienHarmony.Patch）。
    /// </summary>
    private sealed class PatchFailure
    {
        public int Line;
        public string Type = "";
        public string Signature = "";
        public string Target = "";          // Type.Method，和 HarmonyMap 的 target 同一个口径
        public List<string> Kinds = new();
        public string ErrorType = "";       // InvalidProgramException / TypeLoadException ...
        public string Error = "";           // 异常原文（截断）
        public List<Frame> Frames = new();
        public string PatcherFrame = "";    // 栈里第一个能对上已装模组 DLL 的帧
        public string PatcherMod = "";
        public string PatcherId = "";
    }

    private static (string Kind, string Mod, string Target, string Patch)? ParseHarmonyAnnotation(string line)
    {
        // "- POSTFIX RunAndGun: Verse.AI.JobDriver.SetupToils <- Void RunAndGun.Harmony.JobDriver_SetupToils:Postfix(...)"
        var body = line.Length > 2 ? line.Substring(2).Trim() : "";
        var kindEnd = body.IndexOf(' ');
        if (kindEnd <= 0) return null;
        var kind = body.Substring(0, kindEnd);
        var rest = body.Substring(kindEnd + 1).Trim();

        var colon = rest.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0) return null;
        var mod = rest.Substring(0, colon).Trim();
        rest = rest.Substring(colon + 2).Trim();

        var arrow = rest.IndexOf("<-", StringComparison.Ordinal);
        var target = (arrow > 0 ? rest.Substring(0, arrow) : rest).Trim();
        var patch = arrow > 0 ? rest.Substring(arrow + 2).Trim() : "";
        if (mod.Length == 0 || target.Length == 0) return null;
        // 补在 Harmony 自己、日志器上的标注每条栈都会带，属于基础设施，不是这条报错的嫌疑人
        if (target.StartsWith("HarmonyLib.", StringComparison.Ordinal) || target.StartsWith("Verse.Log", StringComparison.Ordinal)) return null;
        return (kind, mod, target, patch);
    }
    /// <summary>
    /// topErrors 的分组键：异常类型 + 日志里第一个引号里的对象名。
    /// 目的是把「同一条因果链的几种写法」并成一条，又不把不同对象的同类错糊在一起
    /// （SpacerSpacer 的 42 条并成一条，CombatExtended.ToolCE 的 35 条仍是另一条）。
    /// </summary>
    private static string RootKey(string head)
    {
        var type = "";
        var typeAt = -1;
        var bare = "";
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                     head, @"\b[A-Za-z_][\w`]*(?:\.[A-Za-z_][\w`]*)*Exception\b"))
        {
            if (bare.Length == 0) bare = m.Value;
            if (m.Value.IndexOf('.') > 0) { type = m.Value; typeAt = m.Index; break; }
        }
        if (type.Length == 0) { type = bare; if (bare.Length > 0) typeAt = head.IndexOf(bare, StringComparison.Ordinal); }

        // 取「第一个像类型/Def 名的引号内容」：优先带点的（CombatExtended.LoadoutPropertiesExtension），
        // 没有就用第一个够长的（SpacerSpacer）。长文本里引号不止一个，固定取第一个会随截断位置漂移。
        var subject = "";
        var firstLong = "";
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(head, "'([^']{6,})'|\"([^\"]{6,})\""))
        {
            var v = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            if (firstLong.Length == 0) firstLong = v;
            if (v.IndexOf('.') > 0 && v.IndexOf(' ') < 0 && v.Length <= 80) { subject = v; break; }
        }
        if (subject.Length == 0) subject = firstLong;
        if (subject.Length > 60) subject = subject[..60];

        // 有具体对象（引用了一段有长度的名字）就按对象归：同一条因果链的几种写法会并到一起，
        // 不同对象仍是不同条目。没有对象时按「异常类型 + 前缀上下文」归，避免把不同模组的 NRE 糊成一坨。
        if (type.Length == 0)
            return TrimToWord(System.Text.RegularExpressions.Regex.Replace(
                System.Text.RegularExpressions.Regex.Replace(head, "'[^']*'|\"[^\"]*\"", "…"), @"\d+", "#"), 160);
        if (subject.Length >= 6) return type + "|s:" + subject;
        var prefix = typeAt > 0 ? head[..typeAt] : "";
        prefix = System.Text.RegularExpressions.Regex.Replace(prefix, @"\d+", "#").Trim();
        if (prefix.Length > 80) prefix = prefix[..80];
        return type + "|p:" + prefix;
    }

    /// <summary>按词边界截断，别在半截单词上切（以前会切出 "Verse.Int" 这种）。</summary>
    private static string TrimToWord(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = s.LastIndexOf(' ', Math.Min(max, s.Length) - 1);
        if (cut < max / 2) cut = max;
        return s[..cut].TrimEnd() + "…";
    }

    private static string Brief(string s, int max = 70) =>
        s.Length <= max ? s : s.Substring(0, max).TrimEnd() + "…";
    private static bool IsEngineFrame(string type) =>
        // 日志器自己、错误恢复包装、Harmony 基础设施：每条栈都会出现，永远不该当嫌疑点
        type.StartsWith("Verse.Log", StringComparison.Ordinal)
        || type == "Verse.AI.JobUtility"
        || type.StartsWith("HarmonyLib.", StringComparison.Ordinal)
        || type.StartsWith("HarmonyMod.", StringComparison.Ordinal)     // Harmony 3 的 RuntimeIL 层
        || type.StartsWith("MonoMod.", StringComparison.Ordinal)
        || type.StartsWith("WaylithClr.", StringComparison.Ordinal)     // 1.7 的 CLR 运行时（MethodBodyUpdater 等）
        || type.StartsWith("Waylith.", StringComparison.Ordinal)
        || type.StartsWith("RimWorldWaylith.", StringComparison.Ordinal)
        || type.StartsWith("ICSharpCode.", StringComparison.Ordinal)
        || type.StartsWith("UnityEngine.", StringComparison.Ordinal)
        || type.StartsWith("UnityEditor.", StringComparison.Ordinal)
        || type.StartsWith("System.", StringComparison.Ordinal)
        || type.StartsWith("Mono.", StringComparison.Ordinal)
        || type.StartsWith("ModelContextProtocol.", StringComparison.Ordinal);

    private static List<Sig> ParseErrorSignatures(List<string> lines)
    {
        var sigs = new List<Sig>();
        Sig? cur = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;

            // 结构化日志：RimArcho 的 ArchoMonitor.log 一行一条 JSON，message / details 里带完整栈
            if (line[0] == '{' && line[line.Length - 1] == '}')
            {
                cur = null;
                var jsonSig = TryParseJsonLine(line);
                if (jsonSig != null) sigs.Add(jsonSig);
                continue;
            }

            var t = line.TrimStart();

            if (t.StartsWith("at ", StringComparison.Ordinal))
            {
                if (cur == null || cur.Frames.Count >= 25) continue;
                var f = ParseFrame(t);
                if (f != null) cur.Frames.Add(f);
                continue;
            }

            // 栈里的 Harmony 标注：- POSTFIX 模组: 目标方法 <- 补丁方法(...)
            if (t.StartsWith("- PREFIX ", StringComparison.Ordinal) || t.StartsWith("- POSTFIX ", StringComparison.Ordinal)
                || t.StartsWith("- TRANSPILER ", StringComparison.Ordinal) || t.StartsWith("- FINALIZER ", StringComparison.Ordinal))
            {
                var ann = ParseHarmonyAnnotation(t);
                if (ann != null && cur != null) cur.Annotated.Add(ann.Value);
                continue;
            }

            if (IsErrorHead(t))
            {
                cur = new Sig { Head = CleanHead(t), IsException = t.Contains("Exception", StringComparison.Ordinal) };
                sigs.Add(cur);
            }
        }
        return sigs;
    }

    /// <summary>
    /// 专门捞「补丁安装阶段就失败」：这类报错不是运行到一半炸的 NRE，而是方法体在装补丁时就被写坏，
    /// 后续每次调用都会抛 InvalidProgramException，而且栈里全是 Harmony / CLR 基础设施，按普通报错排序会被淹没。
    /// </summary>
    private static List<PatchFailure> ParsePatchFailures(List<string> lines)
    {
        lines = FlattenLogLines(lines);
        var list = new List<PatchFailure>();
        for (var i = 0; i < lines.Count; i++)
        {
            var t = StripLogPrefix(lines[i]);
            var m = System.Text.RegularExpressions.Regex.Match(t,
                @"^Error (?:during|while) patching\s+(?<type>[^:]+?)\s*::\s*(?<sig>.+?)\s+with:\s*(?<kinds>.*)$");
            if (!m.Success) continue;

            var sig = m.Groups["sig"].Value.Trim();
            var pf = new PatchFailure
            {
                Line = i + 1,
                Type = m.Groups["type"].Value.Trim(),
                Signature = sig,
                Kinds = ParsePatchKinds(m.Groups["kinds"].Value)
            };

            // 签名形如 "Single SecondaryLovinChanceFactor(Verse.Pawn)"，取方法名对上 HarmonyMap 的 target
            var name = sig;
            var paren = name.IndexOf('(');
            if (paren > 0) name = name.Substring(0, paren);
            var space = name.LastIndexOf(' ');
            if (space >= 0) name = name.Substring(space + 1);
            pf.Target = pf.Type + "." + name.Trim();

            // 紧跟的几行是异常本体 + 栈
            for (var j = i + 1; j < lines.Count && j < i + 80; j++)
            {
                var lt = lines[j].Trim();
                if (lt.Length == 0) continue;
                if (System.Text.RegularExpressions.Regex.IsMatch(lt, @"^\d{4}-\d{2}-\d{2}[ T]")) break;   // 下一条日志，收工
                if (lt.StartsWith("at ", StringComparison.Ordinal))
                {
                    var f = ParseFrame(lt);
                    if (f != null && pf.Frames.Count < 30) pf.Frames.Add(f);
                    continue;
                }
                if (pf.ErrorType.Length == 0 && lt.Contains("Exception", StringComparison.Ordinal))
                {
                    var colon = lt.IndexOf(':');
                    var et = colon > 0 ? lt.Substring(0, colon).Trim() : lt.Trim();
                    var dot = et.LastIndexOf('.');
                    if (dot > 0) et = et.Substring(dot + 1);
                    pf.ErrorType = et;
                    pf.Error = Brief((colon > 0 ? lt.Substring(colon + 1) : lt).Trim(), 140);
                }
            }
            list.Add(pf);
        }
        return list;
    }

    private static List<string> ParsePatchKinds(string s)
    {
        var kinds = new List<string>();
        foreach (var part in s.Split('|'))
        {
            var p = part.Trim();
            if (p.Length == 0) continue;
            var colon = p.IndexOf(':');
            // Harmony 的写法是「pre 空着 | post: 方法签名」：只有标签、没有值的，代表这条补丁没挂，别算进去
            if (colon <= 0 || p.Substring(colon + 1).Trim().Length == 0) continue;
            var head = p.Substring(0, colon).Trim().ToLowerInvariant();
            var mapped = head switch
            {
                "pre" or "prefix" => "prefix",
                "post" or "postfix" => "postfix",
                "trans" or "transpiler" => "transpiler",
                "final" or "finalizer" => "finalizer",
                "ilmanip" or "ilmanipulator" => "ilmanipulator",
                _ => head
            };
            if (mapped.Length > 0 && !kinds.Contains(mapped)) kinds.Add(mapped);
        }
        return kinds;
    }

    private static readonly System.Text.RegularExpressions.Regex RxHarmonyPatchMethod =
        // 补丁方法前面常带返回类型（「patch static System.Boolean RigorMortis.X::Prefix(...)」），
        // 所以不能只认紧贴 :: 的那一段。
        new(@"(?:patch static|patch method static)\s+.+?\s(?<pt>[\w\.\+`]+)::(?<pm>[\w\.<>`]+)\s*\(",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// 捞「Harmony 建包装方法时失败」。日志的形状是三条一组：
    ///   Error in static constructor of RigorMortis.HarmonyInit: TypeInitializationException
    ///   ---> HarmonyException: Patching exception in method &lt;目标方法，或 null&gt;
    ///   ---> &lt;真正的原因，里面常常带补丁类名&gt;
    /// 所以必须从 HarmonyException 那行往里外各看几行，才能同时拿到「谁在装」「补的谁」「为什么失败」。
    /// </summary>
    /// <summary>
    /// 把 JSON-lines 的日志（RimArcho 的 ArchoMonitor.log 就是）摊平成普通行。
    /// 那些日志把整条异常链塞在 message 里，用 \r\n 转义；不摊平的话，所有按行匹配的解析器
    /// 只能看到第一行，既看不到 ---&gt; 后面的原因，也拿不到补丁类名。
    /// </summary>
    private static List<string> FlattenLogLines(List<string> lines)
    {
        var hasJson = false;
        foreach (var l in lines) if (l.StartsWith("{\"timestamp\"", StringComparison.Ordinal)) { hasJson = true; break; }
        if (!hasJson) return lines;   // 文本日志原样返回，别为常见路径多花一次分配

        var outp = new List<string>(lines.Count + 64);
        foreach (var raw in lines)
        {
            if (!raw.StartsWith("{\"timestamp\"", StringComparison.Ordinal)) { outp.Add(raw); continue; }
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                var msg = root.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                var det = root.TryGetProperty("details", out var d) ? d.GetString() ?? "" : "";
                foreach (var part in (msg + "\n" + det).Replace("\r\n", "\n").Split('\n'))
                    outp.Add(part);
            }
            catch { outp.Add(raw); }
        }
        return outp;
    }

    private static List<HarmonyFailure> ParseHarmonyFailures(List<string> lines)
    {
        lines = FlattenLogLines(lines);
        var list = new List<HarmonyFailure>();
        for (var i = 0; i < lines.Count; i++)
        {
            var raw = lines[i].Trim();
            var t = StripLogPrefix(lines[i]);
            // 不要求前面带 HarmonyException：RimArcho 和几个模组自己会把这句话包在别的异常里
            const string marker = "Patching exception in method";
            var at = t.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) continue;

            var f = new HarmonyFailure();
            var tail = t.Substring(at + marker.Length).Trim();
            if (tail.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                // 「method null」就是 TargetMethod() 返回 null：这条补丁找不到它要补的方法
                f.Kind = "target-undefined";
                f.Reason = "TargetMethod() 返回 null，日志这里只写了「method null」";
            }
            else if (tail.Length > 0)
            {
                f.Signature = tail;
                f.Target = TargetFromSignature(tail);
            }

        // 外层：这条 HarmonyException 是谁抛出来的（模组初始化 / 静态构造）
            for (var j = i - 1; j >= 0 && j >= i - 4; j--)
            {
                var p = StripLogPrefix(lines[j]);
                var mo = System.Text.RegularExpressions.Regex.Match(p, @"Error in static constructor of ([^:]+):");
                if (!mo.Success) mo = System.Text.RegularExpressions.Regex.Match(p, @"Error while instantiating a mod of type ([^:]+):");
                if (!mo.Success) continue;
                f.Owner = mo.Groups[1].Value.Trim();
                break;
            }
            // JSON 日志里常是「[TeamBuilders] PatchAll warning: …」，模组自己打的标签就是唯一的归属线索。
            // 前面可能还叠着 RimArcho / Verse 的标签（「[Verse] [TeamBuilders] …」），取最靠里的那个。
            // StripLogPrefix 会吃掉行首那一个 [Tag]，所以标签得从原始行上取
            if (f.Owner.Length == 0) f.Owner = LeadingTag(raw);
            // 连标签都没有时，逆着看栈帧：「at TeamBuild.Mod_TeamBuild..ctor」里的命名空间就是模组的程序集名
            if (f.Owner.Length == 0)
            {
                for (var j = i + 1; j < lines.Count && j < i + 12; j++)
                {
                    var lt = StripLogPrefix(lines[j]).Trim();
                    if (lt.Length == 0) continue;
                    if (System.Text.RegularExpressions.Regex.IsMatch(lt, @"^\d{4}-\d{2}-\d{2}[ T]")) break;
                    var fm = System.Text.RegularExpressions.Regex.Match(lt, @"\bat (?<ns>[A-Za-z_]\w*)\.[\w`.+<>\[\]]*\.\.(?:c?tor|PatchAll)\b");
                    if (!fm.Success) continue;
                    var ns = fm.Groups["ns"].Value;
                    if (ns is "System" or "HarmonyLib" or "Verse" or "Runtime" or "Mono") continue;
                    f.Owner = ns;
                    break;
                }
            }

            // 内层：---> 后面那几行才是原因
            for (var j = i + 1; j < lines.Count && j < i + 12; j++)
            {
                var lt = StripLogPrefix(lines[j]).Trim();
                if (lt.Length == 0) continue;
                if (System.Text.RegularExpressions.Regex.IsMatch(lt, @"^\d{4}-\d{2}-\d{2}[ T]")) break;
                if (!lt.StartsWith("--->", StringComparison.Ordinal)) continue;
                if (ClassifyHarmonyException(f, lt[4..].Trim())) break;
            }

            // 有些日志（包括模组自己打的 WARN）把整条异常链塞在同一行里，用「 | 」连接内层原因；
            // 上面按 ---> 行没认出来时，回头把这一行整体再判一次。
            if (f.Kind.Length != "target-undefined".Length || f.Kind == "patching")
                if (f.Kind is "" or "patching") ClassifyHarmonyException(f, t.Substring(at));

            // 「TargetMethod() 返回 null / unexpected result」：日志点的是补丁自己的 TargetMethod，
            // 那不是被补的方法。把它归到补丁类上，别让 target 显示成 MicvChan17Compat.X.TargetMethod。
            if (f.Target.EndsWith(".TargetMethod", StringComparison.Ordinal) &&
                (t.Contains("unexpected result", StringComparison.OrdinalIgnoreCase) || t.Contains("返回 null", StringComparison.Ordinal)))
            {
                f.PatchType = f.Target[..^".TargetMethod".Length];
                f.PatchMethod = "TargetMethod";
                f.Target = "";
                f.Kind = "target-undefined";
            }

            // 兼容修復类模组会把「已经跳过的旧补丁类」原样抄进日志；那不是当前故障，别当嫌疑人
            if (t.Contains("跳過過時補丁類", StringComparison.Ordinal) || t.Contains("跳过过时补丁类", StringComparison.Ordinal))
            {
                f.Kind = "skipped";
                f.Reason = "兼容修復模組已經跳過這個補丁類（它按舊 API 寫的），不是當前故障";
            }

            if (f.Kind.Length == 0) f.Kind = "patching";
            list.Add(f);
        }
        return list;
    }

    /// <summary>返回 true 表示已经认出来了，不用再看后面那几行。</summary>
    private static bool ClassifyHarmonyException(HarmonyFailure f, string body)
    {
        // TargetMethod() 没找到目标时，Harmony 的原话是「returned an unexpected result: null」
        if (body.Contains("returned an unexpected result", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("returned a null", StringComparison.OrdinalIgnoreCase))
        {
            f.Kind = "target-undefined";
            var pm = System.Text.RegularExpressions.Regex.Match(body, @"(?<pt>[\w\.\+`]+)::(?<pm>TargetMethod|Prepare)\s*\(");
            if (pm.Success) { f.PatchType = pm.Groups["pt"].Value; f.PatchMethod = pm.Groups["pm"].Value; f.Target = ""; }
            f.Reason = "TargetMethod() 返回 null：这条补丁要补的方法在 1.7 里没有";
            return true;
        }

        if (body.Contains("InvalidProgramException", StringComparison.Ordinal))
        {
            f.Kind = "il-invalid";
            var m = System.Text.RegularExpressions.Regex.Match(body, @"invalid program in .+?:\s*(?<why>.+)$");
            f.Reason = TrimToWord(m.Success ? m.Groups["why"].Value : body, 140);
            return true;
        }

        if (body.Contains("Unrelated classes cannot describe", StringComparison.Ordinal))
        {
            // 参数绑定对不上：补丁把 __instance 声明成了别的类型，Harmony 连包装方法都生不出来
            f.Kind = "binding";
            var pm = RxHarmonyPatchMethod.Match(body);
            if (pm.Success) { f.PatchType = pm.Groups["pt"].Value; f.PatchMethod = pm.Groups["pm"].Value; }
            var bd = System.Text.RegularExpressions.Regex.Match(body,
                @"parameter (?<p>\S+) bound to (?<b>\S+?),.*?supplied (?<s>[^,]+?), requested (?<r>[^,]+?)(?:,|$)");
            f.Reason = bd.Success
                ? $"{bd.Groups["p"].Value} 绑到 {bd.Groups["b"].Value}，日志给的实例是 {bd.Groups["s"].Value}，补丁却声明成 {bd.Groups["r"].Value}"
                : TrimToWord(body, 140);
            return true;
        }

        if (body.Contains("Undefined target method", StringComparison.Ordinal))
        {
            // 目标方法没找到：TargetMethod() 返回 null，或 [HarmonyPatch] 指了个 1.7 里不存在的签名
            f.Kind = "target-undefined";
            var pm = RxHarmonyPatchMethod.Match(body);
            if (pm.Success) { f.PatchType = pm.Groups["pt"].Value; f.PatchMethod = pm.Groups["pm"].Value; }
            f.Reason = TrimToWord(body, 140);
            return true;
        }

        if (f.Kind.Length == 0) { f.Kind = "patching"; f.Reason = TrimToWord(body, 140); }
        return false;
    }

    /// <summary>
    /// "static System.Void Verse.Log::Error(System.String text)" → "Verse.Log.Error"。
    /// 泛型类型名里的反引号原样留着，反正只用来对字符串。
    /// </summary>
    private static string TargetFromSignature(string sig)
    {
        var m = System.Text.RegularExpressions.Regex.Match(sig, @"(?<t>[\w\.\+`]+)::(?<n>[\w\.<>`]+)\s*\(");
        return m.Success ? m.Groups["t"].Value + "." + m.Groups["n"].Value : "";
    }

    /// <summary>
    /// 从栈帧的类型名反查是哪个模组：类型所在命名空间的根，通常就是那个模组的程序集名（AlienRace.AlienHarmony → AlienRace.dll）。
    /// 对不上就返回 false，交给调用方决定要不要退回「第一个非引擎帧」。
    /// </summary>
    private static bool TryResolveTypeOwner(string frameType, List<(string Dll, ModMeta Mod)> dlls, out ModMeta? mod, out string name)
    {
        mod = null;
        name = "";
        if (frameType.Length == 0) return false;
        var dot = frameType.IndexOf('.');
        var root = dot > 0 ? frameType.Substring(0, dot) : frameType;
        foreach (var d in dlls)
        {
            var asm = Path.GetFileNameWithoutExtension(d.Dll);
            if (!asm.Equals(root, StringComparison.OrdinalIgnoreCase) && !asm.Equals(frameType, StringComparison.OrdinalIgnoreCase)) continue;
            mod = d.Mod;
            name = string.IsNullOrWhiteSpace(d.Mod.Name) ? d.Mod.Folder : d.Mod.Name;
            return true;
        }
        return false;
    }

    private static Sig? TryParseJsonLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var msg = root.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            if (msg.Length == 0) return null;
            var details = root.TryGetProperty("details", out var d) ? d.GetString() ?? "" : "";
            var level = root.TryGetProperty("level", out var l) ? l.GetString() ?? "" : "";

            var interesting = level.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                || level.Equals("ERR", StringComparison.OrdinalIgnoreCase)
                || level.Equals("WARNING", StringComparison.OrdinalIgnoreCase)
                || level.Equals("WARN", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("Exception", StringComparison.Ordinal);
            if (!interesting) return null;

            var sig = new Sig
            {
                Head = CleanHead(msg),
                IsException = msg.Contains("Exception", StringComparison.Ordinal)
                    || level.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                    || level.Equals("ERR", StringComparison.OrdinalIgnoreCase)
            };
            if (root.TryGetProperty("context", out var ctx) && ctx.ValueKind == JsonValueKind.Object)
            {
                var roles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (ctx.TryGetProperty("roles", out var rl) && rl.ValueKind == JsonValueKind.Object)
                    foreach (var p in rl.EnumerateObject())
                        roles[p.Name] = p.Value.GetString() ?? "";
                if (ctx.TryGetProperty("relatedModIds", out var rids) && rids.ValueKind == JsonValueKind.Array)
                    foreach (var idEl in rids.EnumerateArray())
                    {
                        var id = idEl.GetString();
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        sig.Related.Add((id!, roles.TryGetValue(id!, out var role) && role.Length > 0 ? role : "context"));
                    }
            }
            foreach (var fl in details.Split('\n'))
            {
                if (sig.Frames.Count >= 25) break;
                var ft = fl.Trim();
                if (!ft.StartsWith("at ", StringComparison.Ordinal)) continue;
                var f = ParseFrame(ft);
                if (f != null) sig.Frames.Add(f);
            }
            return sig;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsErrorHead(string t)
    {
        if (t.Length == 0) return false;
        if (t.StartsWith("at ", StringComparison.Ordinal)) return false;
        // 带时间戳/级别/[Tag] 前缀的先剥掉再认：Unity 的 Player.log 每行都带，不剥就永远认不出来
        var s = StripLogPrefix(t);
        if (s.Length == 0) return false;
        if (s.Contains("Exception", StringComparison.Ordinal) && s.Contains(':')) return true;
        // Verse 自己的兜底文案没有冒号也没有 Exception 类名，形如「Exception in SetupToils for pawn …」，
        // 以前是靠时间戳里的冒号误打误撞认出来的，剥掉前缀后就认不出了，这里明写。
        if (s.StartsWith("Exception in ", StringComparison.Ordinal)
            || s.StartsWith("Exception while ", StringComparison.Ordinal)
            || s.StartsWith("Exception ticking ", StringComparison.Ordinal)
            || s.StartsWith("Exception from ", StringComparison.Ordinal)) return true;
        // Harmony 装补丁时就失败：这类行不含「Exception」字样，早期版本整条漏掉
        if (s.StartsWith("Error during patching ", StringComparison.Ordinal)
            || s.StartsWith("Error while patching ", StringComparison.Ordinal)) return true;
        return s.StartsWith("Error in ", StringComparison.Ordinal)
            || s.StartsWith("[ERROR]", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("Error: ", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripLogPrefix(string t)
    {
        var s = t.Trim();
        // 绝大多数行是栈帧，压根不带前缀：不吃正则的钱
        if (s.Length == 0 || (!char.IsAsciiDigit(s[0]) && s[0] != '[')) return s;
        // 时间戳 + 级别 + [Tag]：Unity 的 Player.log 和自建日志都带，去掉才能把同一条报错归到一组
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\d{4}-\d{2}-\d{2}[ T][\d:.,]+\s+(ERROR|ERR|WARN|WARNING|INFO|DEBUG|TRACE)\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\[[^\]]{1,40}\]\s*", "");
        // RimDoctor / 自建日志的时间与级别前缀
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\d{1,2}:\d{2}:\d{2}\s+\[[IWED]\]\s+\S*\s*", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\[(ERROR|Error|WARN|Warning)\]\s*", "");
        return s.Trim();
    }

    /// <summary>只留字母数字并转小写：比模组名 / 目录名 / 标签时用，`[TeamBuilders]` 能对上 Team Builders。</summary>
    private static string NormKey(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>行首连着写的 [Tag]，取最里面那个（`[Verse] [TeamBuilders] …` → TeamBuilders）。</summary>
    private static string LeadingTag(string raw)
    {
        var s = raw.Trim();
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^\d{4}-\d{2}-\d{2}[ T][\d:.,]+\s+(ERROR|ERR|WARN|WARNING|INFO|DEBUG|TRACE)\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var prefix = System.Text.RegularExpressions.Regex.Match(s, @"^(?<tags>(?:\[[^\]]{1,40}\]\s*)+)");
        if (!prefix.Success) return "";
        var inner = System.Text.RegularExpressions.Regex.Matches(prefix.Groups["tags"].Value, @"\[(?<tag>[^\]]{1,40})\]");
        for (var i = inner.Count - 1; i >= 0; i--)
        {
            var tag = inner[i].Groups["tag"].Value.Trim();
            if (tag.Equals("ERROR", StringComparison.OrdinalIgnoreCase) || tag.Equals("WARN", StringComparison.OrdinalIgnoreCase) ||
                tag.Equals("WARNING", StringComparison.OrdinalIgnoreCase) || tag.Equals("INFO", StringComparison.OrdinalIgnoreCase)) continue;
            return tag;
        }
        return "";
    }

    private static string CleanHead(string t)
    {
        var s = StripLogPrefix(t);
        // 内层异常的箭头：同一条报错的两种写法，归到一组
        s = System.Text.RegularExpressions.Regex.Replace(s, @"^(--->|=>|-- >)\s*", "");
        s = s.Trim();
        // 这里只做「别太长」的兜底，真正展示时的截断交给 TrimToWord：先截到 160 再按词边界切，
        // 只会切在已经断掉的半截单词上（"Verse.Int" 那种）。
        return s.Length <= 400 ? s : s[..400];
    }

    private static Frame? ParseFrame(string t)
    {
        var rest = t.Substring(3).Trim();
        var paren = rest.IndexOf('(');
        if (paren > 0) rest = rest.Substring(0, paren);
        // Unity 的老格式是「类型:方法」，Mono / il2cpp 新格式是「类型.方法」，两种都要认
        var sep = rest.LastIndexOf(':');
        if (sep <= 0) sep = rest.LastIndexOf('.');
        if (sep <= 0) return null;
        var type = StripGeneric(rest.Substring(0, sep).Trim());
        var method = StripGeneric(rest.Substring(sep + 1).Trim());
        if (type.Length == 0 || method.Length == 0) return null;
        return new Frame { Type = type, Method = method };
    }

    private static string StripGeneric(string s)
    {
        var lt = s.IndexOf('<');
        if (lt > 0) s = s.Substring(0, lt);
        var tick = s.IndexOf('`');
        if (tick > 0) s = s.Substring(0, tick);
        return s.Trim();
    }

    private static string? ResolveSuspectLog(string root, string version, string? path) =>
        ResolveSuspectLogEx(root, version, path)?.Path;

    /// <summary>
    /// 按来源优先级挑日志，同级再按修改时间：ArchoMonitor（结构化、带 roles）→ Player.log（Unity 原文，带
    /// Harmony 标注）→ ArchoMonitor-prev → RimDoctor 会话日志（是摘要，不是原文）。空文件跳过：游戏刚重启时
    /// ArchoMonitor.log 会被截成 0 字节，那时候按时间挑会挑到一个空壳。
    /// </summary>
    private static (string Path, string Source)? ResolveSuspectLogEx(string root, string version, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            return File.Exists(path) ? (Path.GetFullPath(path), "custom") : null;

        var saveData = Path.Combine(root, version + "-SaveData");
        var picks = new List<(string Path, int Rank)>();
        void Consider(string p, int rank)
        {
            var fi = new FileInfo(p);
            if (fi.Exists && fi.Length > 0) picks.Add((fi.FullName, rank));
        }

        Consider(Path.Combine(saveData, "ArchoMonitor.log"), 0);
        Consider(Path.Combine(saveData, "Player.log"), 1);
        Consider(Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "..", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Player.log")), 1);
        Consider(Path.Combine(saveData, "ArchoMonitor-prev.log"), 2);

        var rdDir = Path.Combine(saveData, "RimDoctor", "Logs");
        if (Directory.Exists(rdDir))
        {
            var rd = Directory.EnumerateFiles(rdDir, "*.log")
                .Select(p => new FileInfo(p)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (rd != null) picks.Add((rd.FullName, 3));
        }

        if (picks.Count == 0) return null;
        var best = picks.OrderBy(x => x.Rank)
                        .ThenByDescending(x => new FileInfo(x.Path).LastWriteTimeUtc)
                        .First();
        var source = best.Rank switch
        {
            0 => "archo",
            1 => "player",
            2 => "archo-prev",
            _ => "rimdoctor"
        };
        return (best.Path, source);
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
        var dir = Path.Combine(LoadoutCatalog.GameDataDir(r, version), "Saves");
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
                // 但游戏在「没有当前版本目录」时会回退到不高于当前版本的最高版本目录（AnomalyPatch 只发
                // 1.5/1.6 却声明支持 1.7，1.7 上跑的就是 1.6 那份 DLL），这里必须跟上，否则整类模组看不见。
                var allowed = AllowedSections(m, version);
                var fallback = allowed == null ? FallbackVersionDir(m.Dir, version) : null;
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
                        if (fallback != null && string.Equals(part, fallback, StringComparison.OrdinalIgnoreCase))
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
    /// 没有当前版本目录时，游戏实际会加载哪个版本目录：不高于当前版本的最高一个。
    /// 例：只发 1.5/1.6 却声明支持 1.7 的模组，1.7 上跑的就是 1.6 那份 DLL。没有可回退的返回 null。
    /// </summary>
    private static string? FallbackVersionDir(string modDir, string version)
    {
        try
        {
            var dirs = Directory.EnumerateDirectories(modDir)
                .Select(d => Path.GetFileName(d))
                .Where(n => !string.IsNullOrEmpty(n) && IsVersionDir(n!))
                .Select(n => n!)
                .ToList();
            if (dirs.Count == 0) return null;
            if (dirs.Any(d => string.Equals(d, version, StringComparison.OrdinalIgnoreCase))) return null;
            var target = VersionKey(version);
            if (target == null) return null;
            return dirs
                .Select(d => (Dir: d, Key: VersionKey(d)))
                .Where(x => x.Key != null && x.Key < target)
                .OrderByDescending(x => x.Key)
                .Select(x => x.Dir)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static int? VersionKey(string name)
    {
        if (name.Length > 0 && (name[0] == 'v' || name[0] == 'V')) name = name[1..];
        var parts = name.Split('.');
        if (parts.Length != 2) return null;
        if (!int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor)) return null;
        return major * 100 + minor;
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
