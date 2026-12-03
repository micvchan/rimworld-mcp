using System.ComponentModel;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol.Server;
using RimworldLogServer.Services;

namespace RimworldLogServer;

[McpServerToolType]
public static class LogTools
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static string Root(string? root) =>
        string.IsNullOrWhiteSpace(root) ? RimWorldPaths.Root : root!;

    private static string Json(object o) => JsonSerializer.Serialize(o, JsonOpts);

    // ---------- 路径解析 ----------

    private static string? LatestRimDoctorLog(string saveData)
    {
        var dir = Path.Combine(saveData, "RimDoctor", "Logs");
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, "*.log")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    /// <summary>
    /// RimArcho 的 ArchoMonitor 也会在 &lt;root&gt;\&lt;ver&gt;-SaveData 下写 ArchoMonitor.log，
    /// 内容格式与 Player.log 相同，这里一并当候选来源。
    /// </summary>
    private static string? LatestArchoMonitorLog(string saveData)
    {
        var best = new[] { "ArchoMonitor.log", "ArchoMonitor-prev.log" }
            .Select(n => Path.Combine(saveData, n))
            .Where(File.Exists)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();
        return best?.FullName;
    }

    private static string? UnityPlayerLog() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "..", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Player.log");

    private static List<(string path, string kind)> Candidates(string root, string version)
    {
        var saveData = Path.Combine(root, version + "-SaveData");
        var list = new List<(string, string)>();
        var player = Path.Combine(saveData, "Player.log");
        if (File.Exists(player)) list.Add((player, "player"));
        var rd = LatestRimDoctorLog(saveData);
        if (rd != null) list.Add((rd, "rimdoctor"));
        var archo = LatestArchoMonitorLog(saveData);
        if (archo != null) list.Add((archo, "archomonitor"));
        var unity = UnityPlayerLog();
        if (File.Exists(unity)) list.Add((Path.GetFullPath(unity), "player"));
        return list;
    }

    private static string? ResolveLog(string root, string version, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            return File.Exists(path) ? path : null;
        var c = Candidates(root, version);
        return c.Count > 0 ? c[0].path : null;
    }

    private static object SigDto(LogSignature s) => new
    {
        id = s.Id,
        level = s.Level,
        count = s.Count,
        firstLine = s.FirstLine,
        lastLine = s.LastLine,
        firstTime = s.FirstTime,
        lastTime = s.LastTime,
        headline = s.Headline,
        mod = s.Mod,
        packageId = s.PackageId,
        confidence = s.Confidence,
        active = s.PackageId == null ? (bool?)null : s.Active,
        evidence = s.Evidence,
        refId = s.Ref,
        sample = s.Sample.Count > 0 ? s.Sample.Take(6).ToArray() : null
    };

    // ---------- 工具 ----------

    [McpServerTool(Name = "list_logs", ReadOnly = true, Idempotent = true),
     Description("列出某个 RimWorld 版本可用的日志文件（Player.log、RimDoctor 会话日志、Unity LocalLow 日志），带大小、修改时间与格式识别，按修改时间倒序。用于在分析前确认该读哪一份。")]
    public static string ListLogs(
        [Description("游戏版本，如 \"1.7\"、\"1.6\"，默认 1.7")] string version = "1.7",
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var items = Candidates(r, version).Select(c =>
        {
            var fi = new FileInfo(c.path);
            string format = "unknown";
            try
            {
                using var sr = new StreamReader(new FileStream(c.path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                var head = new List<string>();
                for (int i = 0; i < 60; i++)
                {
                    var line = sr.ReadLine();
                    if (line == null) break;
                    head.Add(line);
                }
                if (head.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d{1,2}:\d{2}:\d{2}\s+\[[IWED]\]")))
                    format = "rimdoctor";
                else if (head.Any(l => l.StartsWith("Mono path[0]") || l.Contains("Exception in ") || l.Contains("RimWorld by Ludeon")))
                    format = "player";
            }
            catch { }
            return new
            {
                path = c.path,
                kind = c.kind,
                format,
                sizeBytes = fi.Length,
                modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }).OrderByDescending(x => x.modified).ToList();

        return Json(new { version, root = r, count = items.Count, logs = items });
    }

    [McpServerTool(Name = "log_summary", ReadOnly = true, Idempotent = true),
     Description("把 RimWorld 日志按『异常签名』聚合：同类型同消息同栈顶的报错合并成一条，返回出现次数、首次/末次行号与时间、样例栈，并把每条归因到具体模组（packageId / 是否启用 / 置信度）。默认读该版本最新日志；同时给出 byMod 汇总，一眼看出哪个模组在刷屏。")]
    public static string LogSummary(
        [Description("游戏版本，如 \"1.7\"，默认 1.7")] string version = "1.7",
        [Description("日志绝对路径；不传则自动选该版本最新日志")] string? path = null,
        [Description("最多返回多少条签名，默认 20")] int top = 20,
        [Description("最低级别：warning（含警告）或 error（只看报错），默认 warning")] string minLevel = "warning",
        [Description("是否做模组归因，默认 true")] bool attribute = true,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var logPath = ResolveLog(r, version, path);
        if (logPath == null)
            return Json(new { error = "log_not_found", message = $"版本 {version} 下没有找到日志文件", candidates = Candidates(r, version).Select(c => c.path).ToArray() });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        ModIndex? index = null;
        if (attribute)
        {
            try { index = ModIndex.Build(r, version); } catch { index = null; }
        }

        var log = LogParser.Parse(logPath);
        var sigs = LogAnalyzer.Summarize(log, index, minLevel);

        var byMod = sigs.Where(s => s.PackageId != null)
            .GroupBy(s => s.PackageId!)
            .Select(g => new
            {
                mod = g.First().Mod,
                packageId = g.Key,
                active = g.First().Active,
                signatures = g.Count(),
                occurrences = g.Sum(x => x.Count),
                topSignature = g.OrderByDescending(x => x.Count).First().Headline
            })
            .OrderByDescending(x => x.occurrences)
            .Take(15)
            .ToArray();

        var unresolved = sigs.Count(s => s.PackageId == null && s.Level == "error");

        return Json(new
        {
            version,
            log = logPath,
            format = log.Format,
            sizeBytes = new FileInfo(logPath).Length,
            totalLines = log.TotalLines,
            counts = new
            {
                entries = log.Entries.Count,
                errorEntries = log.ErrorCount,
                warningEntries = log.WarningCount,
                errorSignatures = sigs.Count(s => s.Level == "error"),
                warningSignatures = sigs.Count(s => s.Level == "warning"),
                unresolvedErrorSignatures = unresolved
            },
            byMod,
            top = sigs.Take(top).Select(SigDto).ToArray(),
            index = index == null ? null : new { dlls = index.DllCount, namespaces = index.NamespaceCount, buildMs = index.BuildMs, reused = index.ReusedDlls, parsed = index.ParsedDlls },
            durationMs = sw.ElapsedMilliseconds
        });
    }

    [McpServerTool(Name = "log_attribute", ReadOnly = true, Idempotent = true),
     Description("把一段报错文本（异常类型、命名空间、栈帧、类名）归因到模组：返回命中的 packageId、模组名、加载顺序里的启用状态、置信度和命中依据。用于手工核实某条错误到底属于谁，或确认某个类型是否原版。")]
    public static string LogAttribute(
        [Description("要归因的文本，例如 \"Miho.MonoTail.HarmonyPatches:Prefix\" 或整段栈")] string text,
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var index = ModIndex.Build(r, version);

        var tokens = System.Text.RegularExpressions.Regex.Matches(text,
                @"[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*){1,7}")
            .Select(m => m.Value)
            .Where(t => !t.StartsWith("System.") && !t.StartsWith("at "))
            .Distinct()
            .Take(30)
            .ToList();

        var hits = new List<object>();
        foreach (var t in tokens)
        {
            var res = index.Resolve(t);
            if (res.Verdict == "unknown") continue;
            hits.Add(new
            {
                token = t,
                verdict = res.Verdict,
                mod = res.Mod?.Name,
                packageId = res.Mod?.PackageId,
                active = res.Mod?.Active,
                confidence = res.Confidence,
                evidence = res.Evidence
            });
        }

        return Json(new { version, tokens = tokens.Count, index = new { dlls = index.DllCount, namespaces = index.NamespaceCount, mods = index.Mods.Count }, hits });
    }

    [McpServerTool(Name = "log_diff", ReadOnly = true, Idempotent = true),
     Description("对比两份日志（改前 / 改后），只返回新增、消失、出现次数变化的异常签名，并各自归因到模组。用于 A/B 验证：停掉某个模组、换一个补丁、调一次排序后，到底修好了什么、又引入了什么。")]
    public static string LogDiff(
        [Description("改前（基线）日志绝对路径")] string before,
        [Description("改后日志绝对路径")] string after,
        [Description("游戏版本，用于模组归因，默认 1.7")] string version = "1.7",
        [Description("每类最多返回条数，默认 15")] int top = 15,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        if (!File.Exists(before)) return Json(new { error = "file_not_found", path = before });
        if (!File.Exists(after)) return Json(new { error = "file_not_found", path = after });

        var r = Root(root);
        ModIndex? index = null;
        try { index = ModIndex.Build(r, version); } catch { }

        var a = LogAnalyzer.Summarize(LogParser.Parse(before), index, "warning");
        var b = LogAnalyzer.Summarize(LogParser.Parse(after), index, "warning");
        var diff = LogAnalyzer.Diff(a, b);

        return Json(new
        {
            before,
            after,
            beforeSignatures = a.Count,
            afterSignatures = b.Count,
            beforeErrors = a.Where(s => s.Level == "error").Sum(s => s.Count),
            afterErrors = b.Where(s => s.Level == "error").Sum(s => s.Count),
            added = diff.Added.Take(top).Select(SigDto).ToArray(),
            removed = diff.Removed.Take(top).Select(SigDto).ToArray(),
            changed = diff.Changed.Take(top).Select(p => new
            {
                headline = p.after.Headline,
                mod = p.after.Mod,
                packageId = p.after.PackageId,
                beforeCount = p.before.Count,
                afterCount = p.after.Count,
                delta = p.after.Count - p.before.Count
            }).ToArray()
        });
    }

    [McpServerTool(Name = "log_watch", ReadOnly = true, Idempotent = false),
     Description("增量读取日志：从上次读到的位置继续，只返回新增内容里的报错摘要与原始新增行（默认最多 60 行）。用于游戏正在运行时盯盘，反复调用即可，不会重复读旧内容。传 reset=true 从头开始。")]
    public static string LogWatch(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("日志绝对路径；不传则自动选最新")] string? path = null,
        [Description("是否重置读取位置，默认 false")] bool reset = false,
        [Description("最多返回多少行新增原文，默认 60")] int maxLines = 60,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var logPath = ResolveLog(r, version, path);
        if (logPath == null) return Json(new { error = "log_not_found", version });

        var statePath = Path.Combine(ModIndex.StateDir(r), "watch.json");
        var state = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(statePath))
                state = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(statePath)) ?? state;
        }
        catch { }

        var fi = new FileInfo(logPath);
        long offset = 0;
        if (!reset && state.TryGetValue(logPath, out var o) && o <= fi.Length) offset = o;

        string chunk;
        using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.Seek(offset, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            chunk = sr.ReadToEnd();
        }

        state[logPath] = fi.Length;
        try
        {
            Directory.CreateDirectory(ModIndex.StateDir(r));
            File.WriteAllText(statePath, JsonSerializer.Serialize(state));
        }
        catch { }

        var parsed = LogParser.ParseText(chunk, logPath);
        var sigs = LogAnalyzer.Summarize(parsed, null, "warning");
        var newLines = chunk.Split('\n').Where(l => l.Trim().Length > 0).Take(maxLines).ToArray();

        return Json(new
        {
            version,
            log = logPath,
            readFromByte = offset,
            newBytes = chunk.Length,
            newErrors = parsed.ErrorCount,
            newWarnings = parsed.WarningCount,
            newSignatures = sigs.Take(10).Select(s => new { level = s.Level, count = s.Count, headline = s.Headline }).ToArray(),
            lines = newLines
        });
    }

    [McpServerTool(Name = "report_bundle", ReadOnly = true, Idempotent = true),
     Description("把日志分析结果合成一份可直接粘贴的 Markdown 排查报告：整体统计、高频错误表（带指向模组与置信度）、可疑模组表、以及建议先做的几件事。适合贴到贴吧 / 工坊 / issue 求人看，或留一份现场记录。只读日志，不写文件。")]
    public static string ReportBundle(
        [Description("游戏版本，如 \"1.7\"，默认 1.7")] string version = "1.7",
        [Description("日志绝对路径；不传则自动选该版本最新日志")] string? path = null,
        [Description("最多列多少条高频问题，默认 12")] int top = 12,
        [Description("最低级别：warning（含警告）或 error（只看报错），默认 warning")] string minLevel = "warning",
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var logPath = ResolveLog(r, version, path);
        if (logPath == null)
            return Json(new
            {
                error = "log_not_found",
                message = $"版本 {version} 下没有找到日志文件",
                candidates = Candidates(r, version).Select(c => c.path).ToArray()
            });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        ModIndex? index = null;
        try { index = ModIndex.Build(r, version); } catch { index = null; }

        var log = LogParser.Parse(logPath);
        var sigs = LogAnalyzer.Summarize(log, index, minLevel);
        var ordered = sigs.OrderBy(s => s.Level == "error" ? 0 : 1)
            .ThenByDescending(s => s.Count)
            .ToList();

        var errorEntries = log.ErrorCount;
        var warningEntries = log.WarningCount;
        var attributed = ordered.Count(s => s.PackageId != null);
        var byMod = ordered.Where(s => s.PackageId != null)
            .GroupBy(s => s.PackageId!)
            .Select(g => new
            {
                mod = g.First().Mod,
                packageId = g.Key,
                active = g.First().Active,
                signatures = g.Count(),
                occurrences = g.Sum(x => x.Count),
                topSignature = g.OrderByDescending(x => x.Count).First().Headline
            })
            .OrderByDescending(x => x.occurrences)
            .Take(10)
            .ToList();

        var md = new StringBuilder();
        md.AppendLine($"# RimWorld 排查报告（{version}）");
        md.AppendLine();
        md.AppendLine($"- 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm}");
        md.AppendLine($"- 日志：`{logPath}`（{log.Format}，{log.TotalLines} 行，{new FileInfo(logPath).Length / 1024.0 / 1024.0:F1} MB）");
        md.AppendLine($"- 结果：错误 {errorEntries} 条 / 警告 {warningEntries} 条，归并成 {ordered.Count} 条签名，其中 {attributed} 条能指向具体模组");
        md.AppendLine();

        md.AppendLine("## 结论");
        md.AppendLine();
        if (ordered.Count == 0)
            md.AppendLine($"这份日志里没有达到 {minLevel} 级别的问题。");
        else if (errorEntries > 0)
            md.AppendLine($"有 {errorEntries} 条报错。排在最前的是 `{Cell(ordered[0].Headline, 80)}`，出现 {ordered[0].Count} 次" +
                          (ordered[0].Mod != null ? $"，指向 `{Cell(ordered[0].Mod, 60)}`（{ordered[0].Confidence}）。" : "，暂时没能归因到具体模组。"));
        else
            md.AppendLine($"只有警告（{warningEntries} 条），没有报错；多数属于模组兼容性提示，可以先按下面顺序看。");
        md.AppendLine();

        md.AppendLine("## 高频问题");
        md.AppendLine();
        if (ordered.Count == 0)
        {
            md.AppendLine("（无）");
        }
        else
        {
            md.AppendLine("| # | 次数 | 级别 | 报错 | 指向 | 置信度 |");
            md.AppendLine("|---|------|------|------|------|--------|");
            var i = 1;
            foreach (var s in ordered.Take(top))
            {
                var who = s.Mod == null ? "未归因" : s.Mod + (s.PackageId != null ? $"（{s.PackageId}）" : "");
                md.AppendLine($"| {i++} | {s.Count} | {s.Level} | {Cell(s.Headline, 110)} | {Cell(who, 70)} | {s.Confidence ?? "-"} |");
            }
        }
        md.AppendLine();

        md.AppendLine("## 可疑模组（按报错条数）");
        md.AppendLine();
        if (byMod.Count == 0)
        {
            md.AppendLine("（没有能归因到模组的条目；多数是原版/引擎或第三方库的报错）");
        }
        else
        {
            md.AppendLine("| 模组 | packageId | 启用 | 签名数 | 报错条数 |");
            md.AppendLine("|------|-----------|------|--------|----------|");
            foreach (var m in byMod)
                md.AppendLine($"| {Cell(m.mod, 60)} | `{m.packageId}` | {(m.active ? "是" : "否")} | {m.signatures} | {m.occurrences} |");
        }
        md.AppendLine();

        md.AppendLine("## 建议先做的几件事");
        md.AppendLine();
        var step = 1;
        if (byMod.Count > 0)
            md.AppendLine($"{step++}. 先处理排第一的模组 `{byMod[0].packageId}`：停用它跑一轮，看同样的报错是否消失（这是最快的 A/B 验证）。");
        if (ordered.Any(s => s.PackageId == null && s.Level == "error"))
            md.AppendLine($"{step++}. 有 {ordered.Where(s => s.PackageId == null && s.Level == "error").Sum(s => s.Count)} 条报错没能归因（{ordered.Count(s => s.PackageId == null && s.Level == "error")} 条签名）：把样例栈补进帖子，或改用 RimArcho 的日志归因交叉核对。");
        md.AppendLine($"{step++}. 需要对比改动效果时，改前改后各留一份日志，用 log_diff 只回新增/消失的签名。");
        md.AppendLine($"{step++}. 排序层面的问题（缺依赖、packageId 撞车）不在日志里，另跑 rimworld-loadout 的 full_check。");
        md.AppendLine();
        md.AppendLine("---");
        md.AppendLine("由 rimworld-mcp 的 `report_bundle` 生成：只读日志与模组目录，未修改游戏、模组或存档。");

        return Json(new
        {
            version,
            log = logPath,
            format = log.Format,
            counts = new
            {
                errorEntries,
                warningEntries,
                signatures = ordered.Count,
                attributedSignatures = attributed,
                mods = byMod.Count
            },
            markdown = md.ToString(),
            chars = md.Length,
            durationMs = sw.ElapsedMilliseconds,
            note = "markdown 字段就是成品，可直接整段粘贴；不含任何本机隐私路径以外的信息。"
        });

        // 表格单元格：竖线会拆列，换行会断行，长消息截断。
        static string Cell(string? s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return "-";
            var v = s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();
            return v.Length <= max ? v : v[..max] + "…";
        }
    }
}



