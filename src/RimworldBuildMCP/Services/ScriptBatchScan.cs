namespace RimworldBuildServer.Services;

/// <summary>
/// 批量体检模组目录里自带的运行时脚本（.ps1/.bat/.cmd/.vbs/.js/.py/.sh/.reg 等），
/// 复用 <see cref="ScriptGuard"/> 的同一套规则：拉取并执行远端内容、动态执行、
/// 编码命令、超长 base64、进程/服务/注册表操作、反射加载、混淆痕迹。
///
/// 与单文件 `inspect_script` 的区别：那是按下执行前看 build.ps1；这一层把目录里
/// 所有脚本一次性过一遍，不漏掉模组夹带的 .js/.py/.vbs。只静态读文本，不执行。
/// 脚本里出现这些写法是线索不是判决，框架/内容脚本误报仍需人工看。
/// </summary>
public sealed class ScriptItem
{
    public string Path { get; init; } = "";
    public long Bytes { get; init; }
    public int Lines { get; init; }
    public string Sha256 { get; init; } = "";
    public string Risk { get; init; } = "clean";
    public List<ScriptFinding> Findings { get; } = new();
}

public sealed class ScriptBatchReport
{
    public string Root { get; init; } = "";
    public int ScriptCount { get; set; }
    public List<ScriptItem> Scripts { get; } = new();
    public int DangerousCount => Scripts.Count(s => s.Risk == "dangerous");
    public int SuspiciousCount => Scripts.Count(s => s.Risk == "suspicious");
}

public static class ScriptBatchScan
{
    // 文本型运行时脚本。.lnk 是快捷方式、.jar 是二进制，归结构层 scan_mod 管，这里不读。
    private static readonly HashSet<string> ScriptExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".psm1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".py", ".sh", ".reg"
    };

    public static ScriptBatchReport Scan(string root, int maxScripts)
    {
        var report = new ScriptBatchReport { Root = root };
        if (!Directory.Exists(root)) return report;

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.None
        };

        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            if (report.Scripts.Count >= maxScripts) break;
            var dir = stack.Pop();

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", opts); }
            catch { continue; }

            foreach (var file in files)
            {
                if (report.Scripts.Count >= maxScripts) break;

                FileInfo fi;
                try { fi = new FileInfo(file); } catch { continue; }
                if (!fi.Exists) continue;
                if (!ScriptExt.Contains(fi.Extension)) continue;
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                var guard = ScriptGuard.Inspect(file);
                if (!guard.Exists) continue;

                var item = new ScriptItem
                {
                    Path = file,
                    Bytes = guard.Bytes,
                    Lines = guard.Lines,
                    Sha256 = guard.Sha256,
                    Risk = guard.Risk
                };
                item.Findings.AddRange(guard.Findings);
                report.Scripts.Add(item);
            }

            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(dir, "*", opts); }
            catch { continue; }

            foreach (var d in dirs)
            {
                DirectoryInfo di;
                try { di = new DirectoryInfo(d); } catch { continue; }
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                stack.Push(d);
            }
        }

        report.ScriptCount = report.Scripts.Count;
        return report;
    }
}
