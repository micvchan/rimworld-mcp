using System.Diagnostics;
using System.Text;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 本地杀软在单个文件上的一条检出记录。引擎检出是弱线索：只留存威胁名（能解析到时）
/// 和报告摘录，不核实、不定罪。解析不出威胁名时留空，不编造。
/// </summary>
public sealed class AvThreat
{
    public string ThreatName { get; set; } = "";
    public string? ReportExcerpt { get; set; }
}

/// <summary>
/// 本地杀软对单个文件的判定快照。对应 mod-safety 文档里的「本地杀软判定（可选）」。
/// 字段拿不到时留空；判定只进独立证据桶，永远不能单独把模组定成高危。
/// </summary>
public sealed class AvVerdict
{
    public string? Vendor { get; set; }
    public string? ProductVersion { get; set; }
    public string? FilePath { get; set; }
    /// <summary>clean / detected / unknown。</summary>
    public string? State { get; set; }
    public int? ExitCode { get; set; }
    public int? DetectedCount { get; set; }
    public List<AvThreat> Threats { get; set; } = new();
    public DateTimeOffset? ScannedAt { get; set; }
    public string? UnavailableReason { get; set; }
}

/// <summary>本地杀软判定数据源抽象。现阶段只有接口与 Noop 兜底，不调用任何外部程序。</summary>
public interface IAvVerdictSource
{
    /// <summary>对单个文件取一次本地杀软判定；扫描或解析失败时填 UnavailableReason。</summary>
    Task<AvVerdict?> CheckAsync(string filePath, CancellationToken ct);
}

/// <summary>
/// 默认兜底实现：不调用杀软，返回空判定并标 noop_source。
/// 未开启开关、本机没装杀软或 CLI 不可用时用它，保证离线扫描路径不受影响。
/// </summary>
public sealed class NoopAvVerdictSource : IAvVerdictSource
{
    public Task<AvVerdict?> CheckAsync(string filePath, CancellationToken ct) =>
        Task.FromResult<AvVerdict?>(new AvVerdict
        {
            FilePath = filePath,
            UnavailableReason = "noop_source",
            ScannedAt = DateTimeOffset.UtcNow
        });
}

/// <summary>
/// 本地 Kaspersky（avp.com）只读扫描源。调用 SCAN 时固定用 /i0（只报告，不解毒、不删除），
/// 避免我们触发杀软改动模组文件。判定以报告统计块 `Total detected` 为准：退出码在消费版上
/// 不固定（实测检出时为 2，企业版文档为 -80），不能单看退出码。检出行格式：
/// `时间<TAB>路径<TAB>detected<TAB>威胁名`，威胁名解析不出来时只附报告摘录，不编造。
/// </summary>
public sealed class KasperskyAvpSource : IAvVerdictSource
{
    private const int TimeoutMs = 120_000;

    public async Task<AvVerdict?> CheckAsync(string filePath, CancellationToken ct)
    {
        var verdict = new AvVerdict
        {
            Vendor = "Kaspersky",
            FilePath = filePath,
            ScannedAt = DateTimeOffset.UtcNow
        };

        if (string.IsNullOrWhiteSpace(filePath))
        {
            verdict.UnavailableReason = "missing_file_path";
            return verdict;
        }
        if (!File.Exists(filePath))
        {
            verdict.UnavailableReason = "file_not_found";
            return verdict;
        }
        if (!OperatingSystem.IsWindows())
        {
            verdict.UnavailableReason = "non_windows";
            return verdict;
        }

        var cli = ResolveCli();
        if (cli is null)
        {
            verdict.UnavailableReason = "cli_not_found";
            return verdict;
        }

        var reportPath = Path.Combine(Path.GetTempPath(), $"rimworld-avp-{Guid.NewGuid():N}.txt");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = cli,
                Arguments = $"SCAN {Quote(filePath)} /i0 /R:{Quote(reportPath)}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var p = new Process { StartInfo = psi };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

            if (!p.Start())
            {
                verdict.UnavailableReason = "process_start_failed";
                return verdict;
            }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            using (ct.Register(() => { try { p.Kill(true); } catch { } }))
            {
                if (!p.WaitForExit(TimeoutMs))
                {
                    try { p.Kill(true); } catch { }
                    verdict.UnavailableReason = "scan_timeout";
                    return verdict;
                }
                p.WaitForExit();
            }

            verdict.ExitCode = p.ExitCode;
            verdict.ProductVersion = SafeVersion(cli);

            var report = ReadReport(reportPath);
            var detected = ParseDetected(report);
            var threats = ParseThreats(report);
            verdict.DetectedCount = detected;
            verdict.Threats = threats;
            if (detected is > 0)
            {
                verdict.State = "detected";
                if (threats.Count == 0)
                {
                    verdict.Threats.Add(new AvThreat { ReportExcerpt = report });
                }
            }
            else if (p.ExitCode == 0)
            {
                verdict.State = "clean";
            }
            else
            {
                verdict.State = "unknown";
                verdict.UnavailableReason = $"scan_exit_{p.ExitCode}";
                if (threats.Count == 0)
                {
                    verdict.Threats.Add(new AvThreat { ReportExcerpt = report });
                }
            }

            return verdict;
        }
        catch (OperationCanceledException)
        {
            verdict.UnavailableReason = "canceled";
            return verdict;
        }
        catch (Exception e)
        {
            verdict.UnavailableReason = e.GetType().Name;
            return verdict;
        }
        finally
        {
            try { if (File.Exists(reportPath)) File.Delete(reportPath); } catch { }
        }
    }

    private static string? ResolveCli()
    {
        var env = Environment.GetEnvironmentVariable("RIMWORLD_AVP_CLI");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var roots = new[]
        {
            @"C:\Program Files (x86)\Kaspersky Lab",
            @"C:\Program Files\Kaspersky Lab"
        };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            var hit = Directory.EnumerateFiles(root, "avp.com", SearchOption.AllDirectories).FirstOrDefault();
            if (hit is not null) return hit;
        }
        return null;
    }

    private static string? SafeVersion(string cli)
    {
        try { return FileVersionInfo.GetVersionInfo(cli).ProductVersion; }
        catch { return null; }
    }

    private static string ReadReport(string reportPath)
    {
        try
        {
            if (!File.Exists(reportPath)) return "";
            var text = File.ReadAllText(reportPath, Encoding.UTF8);
            return text.Length <= 2000 ? text : text[..2000];
        }
        catch { return ""; }
    }

    private static int? ParseDetected(string report)
    {
        var m = System.Text.RegularExpressions.Regex.Match(report, @"Total detected:\s*(\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    private static List<AvThreat> ParseThreats(string report)
    {
        var list = new List<AvThreat>();
        var lineRx = new System.Text.RegularExpressions.Regex(
            @"\tdetected\t([^\t\r\n]+)",
            System.Text.RegularExpressions.RegexOptions.Compiled);
        foreach (System.Text.RegularExpressions.Match m in lineRx.Matches(report))
        {
            var name = m.Groups[1].Value.Trim();
            if (name.Length > 0) list.Add(new AvThreat { ThreatName = name });
        }
        return list;
    }

    private static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";
}

/// <summary>
/// 本地杀软判定的本地缓存装饰器：按文件内容 SHA256 落台账，避免对同一文件反复调用
/// avp.com。文件内容一变哈希就变，自然重扫；缓存只存本机，不上传任何内容。
/// 缓存结论同样只是线索，不改变“引擎命中不能单独定高危”的口径。
/// </summary>
public sealed class CachedAvVerdictSource : IAvVerdictSource
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromDays(7);
    private readonly IAvVerdictSource _inner;

    public CachedAvVerdictSource(IAvVerdictSource inner) => _inner = inner;

    public async Task<AvVerdict?> CheckAsync(string filePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return await _inner.CheckAsync(filePath, ct).ConfigureAwait(false);

        // 哈希与缓存台账只是加速层：文件被隔离/锁定、无读取权限，或缓存目录不可用时，
        // 不能让异常冒泡到 MCP 工具调用。这里降级为直扫内层源，本次结果也不落缓存。
        string? cachePath = null;
        try
        {
            var hash = FileHash(filePath);
            cachePath = CachePath(hash);
            var cached = ReadCache(cachePath);
            if (cached is { } c && !IsStale(c.scannedAt))
                return c.verdict;
        }
        catch
        {
            cachePath = null;
        }

        var verdict = await _inner.CheckAsync(filePath, ct).ConfigureAwait(false);
        if (verdict is { UnavailableReason: null } && cachePath is not null)
            WriteCache(cachePath, verdict);
        return verdict;
    }

    private static bool IsStale(DateTimeOffset scannedAt) =>
        DateTimeOffset.UtcNow - scannedAt > CacheTtl;

    private static string FileHash(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var fs = File.OpenRead(path);
        var bytes = sha.ComputeHash(fs);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string CachePath(string hash)
    {
        var root = SafeRoot();
        var dir = Path.Combine(root, "_State", "av");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{hash}.json");
    }

    private static string SafeRoot()
    {
        try { return RimWorldPaths.Root; }
        catch { return Path.Combine(Path.GetTempPath(), "rimworld-av-cache"); }
    }

    private static (DateTimeOffset scannedAt, AvVerdict verdict)? ReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("scannedAt", out var at)) return null;
            var scannedAt = at.GetDateTimeOffset();
            if (!doc.RootElement.TryGetProperty("verdict", out var el) || el.ValueKind != System.Text.Json.JsonValueKind.Object)
                return null;
            var verdict = System.Text.Json.JsonSerializer.Deserialize<AvVerdict>(el.GetRawText());
            return verdict is null ? null : (scannedAt, verdict);
        }
        catch { return null; }
    }

    private static void WriteCache(string path, AvVerdict verdict)
    {
        try
        {
            var entry = new { scannedAt = DateTimeOffset.UtcNow, verdict };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(entry));
        }
        catch { /* 缓存写失败不影响扫描主流程 */ }
    }
}

/// <summary>
/// 数据源选择：默认走 Noop 离线兜底；只有把环境变量 RIMWORLD_AV_CHECK
/// 设为 1（或 true）才切到本地杀软扫描源。离线扫描路径不受影响。
/// </summary>
public static class AvVerdictSourceFactory
{
    public static IAvVerdictSource Default
    {
        get
        {
            var v = Environment.GetEnvironmentVariable("RIMWORLD_AV_CHECK");
            var enabled = string.Equals(v, "1", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
            return enabled ? new CachedAvVerdictSource(new KasperskyAvpSource()) : new NoopAvVerdictSource();
        }
    }
}
