using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace RimworldBuildServer.Services;

/// <summary>
/// 一个模组目录里的构建脚本是要被执行的代码。`build_mod` 会跑它，
/// 所以执行之前必须先看清它是什么：谁写的、多大、有没有肉眼可见的下载/执行动作。
///
/// 这里不做"杀毒"，也不假装能判定善恶。它只做两件事：
///   1. 把脚本的身份钉死（SHA-256、大小、行数），让同一个脚本下次还是同一个；
///   2. 把明显会拉取或执行外部内容的写法标出来，让人在按下执行前看见。
///
/// 判为 dangerous 不等于恶意，只等于"这段代码有能力做任何事，你需要亲自看一眼"。
/// </summary>
public sealed class ScriptReport
{
    public string Path { get; init; } = "";
    public bool Exists { get; init; }
    public long Bytes { get; init; }
    public int Lines { get; init; }
    public string Sha256 { get; init; } = "";
    public string Risk { get; init; } = "clean";      // clean | suspicious | dangerous
    public List<ScriptFinding> Findings { get; init; } = new();
}

public sealed class ScriptFinding
{
    public string Level { get; init; } = "";          // dangerous | suspicious
    public string Rule { get; init; } = "";
    public int Line { get; init; }
    public string Excerpt { get; init; } = "";
}

public static class ScriptGuard
{
    private const long MaxInspectBytes = 2 * 1024 * 1024;   // 2 MB: 超出只摘要不扫描

    private sealed record Rule(string Level, string Name, Regex Pattern);

    private static readonly Rule[] Rules =
    {
        // 拉取并执行远端内容 —— 这是"脚本变成下载器"的典型形状
        new("dangerous", "download-and-execute", R(@"\b(Invoke-WebRequest|iwr|Invoke-RestMethod|irm|curl|wget|DownloadString|DownloadData|DownloadFile|WebClient|HttpClient)\b")),
        new("dangerous", "dynamic-execution",   R(@"\b(Invoke-Expression|iex|Start-Job|Start-ThreadJob|Add-Type)\b")),
        new("dangerous", "encoded-command",     R(@"(-EncodedCommand|-enc\s+[A-Za-z0-9+/=]{40,})")),
        new("dangerous", "base64-blob",         R(@"('[A-Za-z0-9+/=]{200,}'|""[A-Za-z0-9+/=]{200,}"")")),
        new("dangerous", "process-spawn",       R(@"\b(Start-Process|& *\$|cmd(\.exe)?\s+/c|schtasks|reg\s+add|net\s+user)\b")),
        new("dangerous", "shellcode-ish",       R(@"(VirtualAlloc|CreateThread|Marshal\.Copy|\[Reflection\.Assembly\]::Load|Assembly\]::LoadFrom)")),
        // 跨语言：Python 起子进程/动态导入、拉下载；shell 管道交给解释器执行
        new("dangerous", "python-exec",          R(@"\b(os\.system|subprocess\.(Popen|call|run|check_output|check_call)|__import__)\b")),
        new("dangerous", "python-download",     R(@"\b(urllib\.request|requests\.(get|post|head|put))\b")),
        new("dangerous", "shell-pipe-exec",     R(@"\|\s*(bash|sh|zsh|cmd|powershell|pwsh)\b")),

        // 可疑但常见于正常构建脚本：写注册表、改执行策略、访问用户目录以外的地方
        new("suspicious", "execution-policy",   R(@"Set-ExecutionPolicy")),
        new("suspicious", "writes-outside",     R(@"(C:\\Windows|%APPDATA%|%LOCALAPPDATA%|Startup|Run\\)")),
        new("suspicious", "credential-path",    R(@"(\.ssh\\|\.aws\\|login data|Cookies|wallet|\.env\b)")),
        new("suspicious", "obfuscation",        R(@"(-join\s*\(|\$PSHome|FromBase64String|\[char\]\d+.*\[char\]\d+)")),
        // 跨语言：动态求值、解码内嵌载荷、source 脚本
        new("suspicious", "dynamic-eval",       R(@"\b(eval|exec|compile)\s*\(")),
        new("suspicious", "decode-payload",      R(@"\b(b64decode|base64\s+-d|base64\s+--decode)\b")),
        new("suspicious", "shell-source",       R(@"^\s*source\s+")),
    };

    private static Regex R(string p) =>
        new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>读脚本、算摘要、按规则扫一遍。不执行任何东西。</summary>
    public static ScriptReport Inspect(string? scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
            return new ScriptReport { Path = scriptPath ?? "", Exists = false };

        var fi = new FileInfo(scriptPath);
        string sha;
        using (var fs = File.OpenRead(scriptPath))
            sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();

        var report = new ScriptReport
        {
            Path = scriptPath,
            Exists = true,
            Bytes = fi.Length,
            Sha256 = sha
        };

        // 太大就不逐行扫了：摘要已经够钉身份，内容让人自己看
        if (fi.Length > MaxInspectBytes)
        {
            report.Findings.Add(new ScriptFinding
            {
                Level = "suspicious",
                Rule = "oversized-script",
                Line = 0,
                Excerpt = $"脚本 {fi.Length / 1024} KB，超过扫描上限，未逐行检查"
            });
            report = WithRisk(report);
            return report;
        }

        string[] lines;
        try { lines = File.ReadAllLines(scriptPath); }
        catch (Exception ex)
        {
            report.Findings.Add(new ScriptFinding { Level = "suspicious", Rule = "unreadable", Excerpt = ex.Message });
            return WithRisk(report);
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            // 注释行里出现 curl 不该报警：覆盖 # // :: ' 与 BAT 的 REM
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("#") || trimmed.StartsWith("//") || trimmed.StartsWith("::")
                || trimmed.StartsWith("'")
                || Regex.IsMatch(trimmed, @"^rem\b", RegexOptions.IgnoreCase)) continue;

            foreach (var rule in Rules)
            {
                if (!rule.Pattern.IsMatch(line)) continue;
                report.Findings.Add(new ScriptFinding
                {
                    Level = rule.Level,
                    Rule = rule.Name,
                    Line = i + 1,
                    Excerpt = line.Length > 160 ? line[..160] : line
                });
            }
        }

        return WithRisk(report, lines.Length);
    }

    private static ScriptReport WithRisk(ScriptReport r, int lines = -1) => new()
    {
        Path = r.Path,
        Exists = r.Exists,
        Bytes = r.Bytes,
        Lines = lines >= 0 ? lines : r.Lines,
        Sha256 = r.Sha256,
        Findings = r.Findings,
        Risk = r.Findings.Any(f => f.Level == "dangerous") ? "dangerous"
             : r.Findings.Count > 0 ? "suspicious"
             : "clean"
    };

    /// <summary>人话摘要，直接进工具输出。</summary>
    public static string Summarize(ScriptReport r)
    {
        if (!r.Exists) return "没有构建脚本。";
        var head = $"build.ps1 {r.Bytes} 字节 / {r.Lines} 行 / sha256 {r.Sha256}";
        if (r.Risk == "clean") return head + "，未发现拉取或执行外部内容的写法。";
        return head + $"，有 {r.Findings.Count} 处需要你亲自看：" +
               string.Join("；", r.Findings.Take(5).Select(f => $"第 {f.Line} 行 {f.Rule}"));
    }
}
