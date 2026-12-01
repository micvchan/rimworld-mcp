using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;

namespace RimworldBuildServer.Tools;

/// <summary>
/// 进程侧能力：启动 / 关闭游戏、看状态、跑一轮冒烟测试。
///
/// 明确的能力边界：这里只能 spawn 进程和读日志，**不能点击游戏界面**。
/// 合成鼠标需要桌面与窗口句柄，stdio 服务没有这两个东西；把它塞进来会让
/// 「只读文件、可审计」这条卖点变成「能注入输入」。所以分工是：
///   本服务 = 启动、等待、收日志、给判决；
///   调用方（人或 agent）= 界面上真正需要点的那几下。
/// </summary>
[McpServerToolType]
public static class GameTools
{
    private static readonly JsonSerializerOptions J = new() { WriteIndented = true };
    private static string Root => RimWorldPaths.Root;
    private static string DefVersion => Environment.GetEnvironmentVariable("RIMWORLD_VERSION") ?? "1.7";
    private static string S(string? v) => string.IsNullOrWhiteSpace(v) ? DefVersion : v!;

    private static string Err(string code, string msg, object? extra = null) =>
        JsonSerializer.Serialize(new { ok = false, error = code, message = msg, extra }, J);

    private static string VersionDir(string ver) => Path.Combine(Root, ver);

    private static string SaveDataDir(string ver) => Path.Combine(Root, ver + "-SaveData");

    /// <summary>可执行文件：允许 RIMWORLD_GAME_EXE 覆盖，找不到就返回 null，由调用方报错。</summary>
    private static string? ExeOrNull(string ver)
    {
        var env = Environment.GetEnvironmentVariable("RIMWORLD_GAME_EXE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        foreach (var name in new[] { "RimWorldWin64.exe", "RimWorld.exe" })
        {
            var p = Path.Combine(VersionDir(ver), name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>日志：RimArcho 那份信息最全，其次 Unity 的 Player.log。</summary>
    private static string? LogOrNull(string ver)
    {
        foreach (var name in new[] { "ArchoMonitor.log", "Player.log" })
        {
            var p = Path.Combine(SaveDataDir(ver), name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static List<Process> Running()
    {
        var list = new List<Process>();
        foreach (var n in new[] { "RimWorld", "RimWorldWin64" })
        {
            try { list.AddRange(Process.GetProcessesByName(n)); } catch { }
        }
        return list;
    }

    private static object Describe(Process p)
    {
        string? path = null;
        try { path = p.MainModule?.FileName; } catch { }
        return new
        {
            pid = p.Id,
            name = p.ProcessName,
            path,
            startedAt = TryStart(p),
            windowTitle = p.MainWindowTitle,
            responding = TryResponding(p),
            workingSetMB = Math.Round(p.WorkingSet64 / 1024.0 / 1024.0, 1)
        };
    }

    private static DateTime? TryStart(Process p)
    {
        try { return p.StartTime; } catch { return null; }
    }

    private static bool? TryResponding(Process p)
    {
        try { return p.Responding; } catch { return null; }
    }

    private static int ActiveMods(string ver)
    {
        try
        {
            var cfg = Path.Combine(SaveDataDir(ver), "Config", "ModsConfig.xml");
            if (!File.Exists(cfg)) return -1;
            var text = File.ReadAllText(cfg);
            return Regex.Matches(text, "<li>").Count;
        }
        catch { return -1; }
    }

    private static long SizeOrZero(string? path)
    {
        try { return path != null && File.Exists(path) ? new FileInfo(path).Length : 0; } catch { return 0; }
    }

    /// <summary>从 byte offset 起读新增内容；文件被截短（重启换档）时从头读。</summary>
    private static string ReadNew(string path, long offset, int maxBytes = 4 * 1024 * 1024)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < offset) offset = 0;
            fs.Seek(offset, SeekOrigin.Begin);
            var take = (int)Math.Min(maxBytes, fs.Length - offset);
            var buf = new byte[take];
            var read = fs.Read(buf, 0, take);
            return Encoding.UTF8.GetString(buf, 0, read);
        }
        catch { return ""; }
    }

    private static readonly string[] FatalMarkers =
    {
        "Exception in", "Error in ", "Could not load", "static constructor of",
        "XML error", "Config error", "Failed to load", "TypeLoadException",
        "MissingMethodException", "MissingFieldException", "NullReferenceException",
        "UnityException", "Exception:"
    };

    /// <summary>只做粗分类，把可疑行成堆丢给调用方；归因交给 rimworld-log 的 log_summary。</summary>
    private static (int hits, List<object> top, List<string> types) Suspicious(string text)
    {
        var lines = text.Split('\n');
        var buckets = new Dictionary<string, (int n, string sample)>(StringComparer.Ordinal);
        var hits = 0;
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (!FatalMarkers.Any(m => line.Contains(m, StringComparison.OrdinalIgnoreCase))) continue;
            hits++;
            var key = line.Length > 160 ? line.Substring(0, 160) : line;
            if (buckets.TryGetValue(key, out var b)) buckets[key] = (b.n + 1, b.sample);
            else buckets[key] = (1, line);
            foreach (Match m in Regex.Matches(line, @"([A-Za-z_][A-Za-z0-9_.]*Exception)"))
                types.Add(m.Groups[1].Value);
        }
        var top = buckets
            .OrderByDescending(kv => kv.Value.n)
            .Take(12)
            .Select(kv => (object)new { count = kv.Value.n, line = kv.Value.sample })
            .ToList();
        return (hits, top, types.OrderBy(t => t, StringComparer.Ordinal).ToList());
    }

    [McpServerTool, Description("游戏当前状态：有没有 RimWorld 进程在跑（含窗口标题、是否响应、内存）、解析到的可执行文件、日志文件大小与最后写入时间、ModsConfig 里启用了多少个模组。只读，不启动也不关闭。")]
    public static string game_status(
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null)
    {
        var ver = S(version);
        var procs = Running();
        var exe = ExeOrNull(ver);
        var log = LogOrNull(ver);

        return JsonSerializer.Serialize(new
        {
            ok = true,
            version = ver,
            gameDir = VersionDir(ver),
            gameDirExists = Directory.Exists(VersionDir(ver)),
            exe,
            exeSource = Environment.GetEnvironmentVariable("RIMWORLD_GAME_EXE") != null ? "RIMWORLD_GAME_EXE" : "game dir",
            running = procs.Count > 0,
            processes = procs.Select(Describe).ToList(),
            saveDataDir = SaveDataDir(ver),
            log,
            logBytes = SizeOrZero(log),
            logLastWrite = log != null && File.Exists(log) ? File.GetLastWriteTime(log) : (DateTime?)null,
            activeMods = ActiveMods(ver),
            note = procs.Count > 1
                ? "同时有多个 RimWorld 进程，启动/关闭接口会拒绝执行，先人工确认哪个是要留的。"
                : null
        }, J);
    }

    [McpServerTool, Description("启动游戏（不点界面、不注入输入）。启动前会确认没有已在跑的实例，启动后按 waitSeconds 观察：进程是否还活着、有没有提前退出、日志新增了多少字节。桌面上剩下的『载入存档 / 进主菜单』这类点击仍要人来做。必须传 confirm:true。")]
    public static string game_launch(
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("额外的命令行参数，原样传给游戏（不填则不带）。本服务不猜参数名")] string? args = null,
        [Description("启动后观察多少秒，默认 15，最大 600")] int waitSeconds = 15,
        [Description("必须显式传 true 才会真的启动进程")] bool confirm = false)
    {
        var ver = S(version);
        if (!confirm)
            return Err("confirm_required",
                "启动游戏会拉起一个真实进程、占用显存并可能改动存档目录。确认要启动就再调一次并传 confirm:true。");

        var running = Running();
        if (running.Count > 0)
            return Err("already_running",
                "已有 RimWorld 进程在跑，拒绝再启动一个（会抢 ModsConfig 与日志）。要重启先调 game_stop。",
                running.Select(Describe).ToList());

        var exe = ExeOrNull(ver);
        if (exe == null)
            return Err("exe_not_found",
                $"在 {VersionDir(ver)} 下找不到 RimWorldWin64.exe / RimWorld.exe。可用环境变量 RIMWORLD_GAME_EXE 指定可执行文件。");

        var log = LogOrNull(ver);
        var offset = SizeOrZero(log);
        waitSeconds = Math.Clamp(waitSeconds, 1, 600);

        Process? p = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args ?? "",
                WorkingDirectory = VersionDir(ver),
                UseShellExecute = false
            };
            p = Process.Start(psi);
        }
        catch (Exception ex)
        {
            return Err("launch_failed", ex.Message, new { exe, args });
        }

        if (p == null) return Err("launch_failed", "Process.Start 返回 null", new { exe });

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < waitSeconds && !p.HasExited)
            Thread.Sleep(500);

        var exited = p.HasExited;
        var grew = SizeOrZero(log) - offset;
        var added = log != null ? ReadNew(log, offset) : "";
        var (hits, top, types) = Suspicious(added);

        return JsonSerializer.Serialize(new
        {
            ok = exited ? false : true,
            version = ver,
            pid = p.Id,
            exe,
            args = args ?? "",
            waitedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
            stillRunning = !exited,
            exitedEarly = exited,
            exitCode = exited ? p.ExitCode : (int?)null,
            log,
            logBytesAdded = grew,
            logSuspiciousLines = hits,
            logTopSignatures = top,
            exceptionTypes = types,
            hint = exited
                ? "进程在观察窗口内退出了，通常是启动即崩：拿上面的 exceptionTypes 去 rimworld-log 的 log_summary 做归因。"
                : "进程还活着。界面上的『载入存档 / 点开选项』这一步本服务做不到，需要用桌面自动化或人工完成。"
        }, J);
    }

    [McpServerTool, Description("关闭游戏进程：先发正常关闭消息（等同点窗口的 X，游戏会走正常退出），等不到就用 force 强杀。强杀会丢未保存的殖民地，所以 force 必须和 confirm 一起显式给。")]
    public static string game_stop(
        [Description("游戏版本，仅用于回报信息，默认 1.7")] string? version = null,
        [Description("必须显式传 true 才会真的关进程")] bool confirm = false,
        [Description("正常关闭等不到时是否强杀，默认 false")] bool force = false,
        [Description("等正常关闭多少秒，默认 20")] int waitSeconds = 20)
    {
        if (!confirm)
            return Err("confirm_required", "关闭游戏可能导致未保存的进度丢失。确认要关就再调一次并传 confirm:true。");

        var ver = S(version);
        var procs = Running();
        if (procs.Count == 0)
            return JsonSerializer.Serialize(new { ok = true, version = ver, closed = 0, note = "没有在跑的 RimWorld 进程。" }, J);

        var log = LogOrNull(ver);
        var offset = SizeOrZero(log);
        var steps = new List<object>();
        waitSeconds = Math.Clamp(waitSeconds, 1, 120);

        foreach (var p in procs)
        {
            var graceful = false;
            try { graceful = p.CloseMainWindow(); } catch { }
            steps.Add(new { pid = p.Id, action = "CloseMainWindow", accepted = graceful });
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < waitSeconds && Running().Count > 0)
            Thread.Sleep(500);

        var left = Running();
        if (left.Count > 0 && force)
        {
            foreach (var p in left)
            {
                try { p.Kill(entireProcessTree: true); steps.Add(new { pid = p.Id, action = "Kill", accepted = true }); }
                catch (Exception ex) { steps.Add(new { pid = p.Id, action = "Kill", accepted = false, error = ex.Message }); }
            }
            Thread.Sleep(1500);
            left = Running();
        }

        var added = log != null ? ReadNew(log, offset) : "";
        var (hits, top, _) = Suspicious(added);

        return JsonSerializer.Serialize(new
        {
            ok = left.Count == 0,
            version = ver,
            closed = procs.Count - left.Count,
            remaining = left.Select(Describe).ToList(),
            waitedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
            forceUsed = force,
            steps,
            logTailSuspiciousLines = hits,
            logTopSignatures = top,
            note = left.Count > 0 && !force
                ? "进程还在。窗口可能不在当前桌面，正常关闭消息送不到；确认可以丢进度的话传 force:true。"
                : null
        }, J);
    }

    [McpServerTool, Description("冒烟测试：确认没有在跑的实例 → 记下日志位置 → 启动 → 观察 waitSeconds → 只统计这段新增日志里的异常签名 → 给出 pass / warn / fail_fast 判决。它验证的是『能起来、不新增崩溃』，不是玩法；需要点界面的验收还得人工或桌面自动化补最后一段。必须传 confirm:true（dryRun 除外）。")]
    public static string smoke_test(
        [Description("游戏版本：1.6 或 1.7，默认 1.7")] string? version = null,
        [Description("观察窗口秒数，默认 90，最大 900")] int waitSeconds = 90,
        [Description("额外的命令行参数，原样传给游戏")] string? args = null,
        [Description("只报告将要做什么，不启动进程")] bool dryRun = false,
        [Description("必须显式传 true 才会真的启动进程")] bool confirm = false)
    {
        var ver = S(version);
        var exe = ExeOrNull(ver);
        var log = LogOrNull(ver);
        var running = Running();
        waitSeconds = Math.Clamp(waitSeconds, 5, 900);

        if (dryRun)
        {
            return JsonSerializer.Serialize(new
            {
                ok = true,
                dryRun = true,
                version = ver,
                exe,
                exeFound = exe != null,
                gameDir = VersionDir(ver),
                log,
                logBytes = SizeOrZero(log),
                activeMods = ActiveMods(ver),
                runningProcesses = running.Select(Describe).ToList(),
                wouldRun = new
                {
                    waitSeconds,
                    args = args ?? "",
                    blockedBy = running.Count > 0 ? "already_running" : null,
                    logOffset = SizeOrZero(log)
                },
                note = "dryRun 不启动进程。真跑要 confirm:true，且要求当前没有 RimWorld 在运行。"
            }, J);
        }

        if (!confirm)
            return Err("confirm_required", "冒烟测试会真的启动游戏并占用一段时间。确认要跑就再调一次并传 confirm:true，或先传 dryRun:true 看计划。");

        if (exe == null)
            return Err("exe_not_found", $"在 {VersionDir(ver)} 下找不到可执行文件。", new { gameDir = VersionDir(ver) });
        if (running.Count > 0)
            return Err("already_running", "已有 RimWorld 在跑，冒烟测试要求干净的起点。先 game_stop。",
                running.Select(Describe).ToList());

        var offset = SizeOrZero(log);
        var startedAt = DateTime.Now;
        Process? p = null;
        try
        {
            p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args ?? "",
                WorkingDirectory = VersionDir(ver),
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            return Err("launch_failed", ex.Message, new { exe });
        }
        if (p == null) return Err("launch_failed", "Process.Start 返回 null", new { exe });

        var sw = Stopwatch.StartNew();
        var exitedEarly = false;
        while (sw.Elapsed.TotalSeconds < waitSeconds && !p.HasExited)
            Thread.Sleep(1000);
        exitedEarly = p.HasExited;

        var added = log != null ? ReadNew(log, offset) : "";
        var (hits, top, types) = Suspicious(added);
        var addedBytes = SizeOrZero(log) - offset;

        string verdict;
        if (exitedEarly) verdict = "fail_fast";
        else if (hits > 0) verdict = "warn";
        else verdict = "pass";

        return JsonSerializer.Serialize(new
        {
            ok = verdict != "fail_fast",
            verdict,
            version = ver,
            pid = p.Id,
            startedAt,
            waitedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
            exitedEarly,
            exitCode = exitedEarly ? p.ExitCode : (int?)null,
            stillRunning = !exitedEarly,
            log,
            logBytesAdded = addedBytes,
            suspiciousLineCount = hits,
            topSignatures = top,
            exceptionTypes = types,
            meaning = verdict switch
            {
                "fail_fast" => "进程在观察窗口内退出：启动即崩。拿 exceptionTypes 去 rimworld-log 做归因，别继续往下点界面。",
                "warn" => "进程活着，但这段日志里出现了异常行。可能是某个模组在加载期失败而游戏继续跑——去归因，不要当通过。",
                _ => "进程在窗口内保持运行，且这段日志里没有出现异常行。只证明『起得来、没新增崩溃』，玩法与新 UI 仍需人工验收。"
            },
            nextSteps = new[]
            {
                "要归因就把 log 与 exceptionTypes 交给 rimworld-log 的 log_summary / log_attribute。",
                "需要进殖民地验证功能时，界面上的点击由桌面自动化或人工完成；本服务只负责启动与判定。",
                "测试结束调 game_stop（confirm:true）收尾，别把进程留在后台。"
            }
        }, J);
    }
}
