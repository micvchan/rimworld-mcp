using System.Diagnostics;
using System.Text;

namespace RimworldLoadoutServer.Services;

public sealed class SortRunResult
{
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = "";
    public string StdErr { get; set; } = "";
    public long DurationMs { get; set; }
    public string Warnings { get; set; } = "";
    public string BackupPath { get; set; } = "";
    public bool Applied { get; set; }
}

/// <summary>调用项目里已有的 RimDoctorAutoSort.ps1，不重写排序算法。</summary>
public static class SortRunner
{
    public static string ScriptPath(string root, string version) =>
        Path.Combine(root, version, "Tools", "RimDoctorAutoSort.ps1");

    public static SortRunResult Run(
        string root, string version,
        string modsConfigPath,
        bool apply, bool tiered, bool saveBaseline, bool force, bool strict,
        int timeoutMs = 240000)
    {
        var script = ScriptPath(root, version);
        var result = new SortRunResult();
        if (!File.Exists(script))
        {
            result.ExitCode = -1;
            result.StdErr = $"找不到排序脚本：{script}";
            return result;
        }

        var baseline = Path.Combine(root, version, "Tools", "KnownGoodLoadOrder.txt");
        var args = new StringBuilder();
        args.Append("-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ");
        args.Append(Quote(script));
        args.Append(" -GameDir ").Append(Quote(Path.Combine(root, version)));
        args.Append(" -ModsConfig ").Append(Quote(modsConfigPath));
        if (File.Exists(baseline)) args.Append(" -Baseline ").Append(Quote(baseline));
        if (apply) args.Append(" -Apply");
        if (tiered) args.Append(" -Tiered");
        // 默认模式把 About.xml 的依赖/loadAfter 当警告；-Strict 才当硬约束去搬动。
        if (strict) args.Append(" -Strict");
        if (saveBaseline) args.Append(" -SaveBaseline");
        if (force) args.Append(" -Force");

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = args.ToString(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.Combine(root, version)
        };

        var sw = Stopwatch.StartNew();
        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            result.ExitCode = -2;
            result.StdErr = "排序脚本超时";
        }
        else
        {
            p.WaitForExit();
            result.ExitCode = p.ExitCode;
        }
        sw.Stop();

        result.DurationMs = sw.ElapsedMilliseconds;
        result.StdOut = stdout.ToString().Trim();
        result.StdErr = stderr.ToString().Trim();

        var warnIdx = result.StdOut.IndexOf("警告 (", StringComparison.Ordinal);
        if (warnIdx >= 0) result.Warnings = result.StdOut[warnIdx..].Trim();

        var backupMatch = System.Text.RegularExpressions.Regex.Match(result.StdOut, @"备份[:：]\s*(.+)$", System.Text.RegularExpressions.RegexOptions.Multiline);
        if (backupMatch.Success) result.BackupPath = backupMatch.Groups[1].Value.Trim();
        result.Applied = result.StdOut.Contains("已套用並驗證通過") || result.StdOut.Contains("已套用并验证通过");
        return result;
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
}
