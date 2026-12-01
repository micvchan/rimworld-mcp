using System.Text;

namespace RimworldBuildServer.Services;

/// <summary>
/// 一个模组目录里除了代码和 XML 还可能有别的东西：装成图片的可执行文件、
/// 会指向目录外的符号链接、在 build_mod 时被顺带执行的脚本、带 DTD 的 XML。
///
/// 这个扫描只回答"这里有什么"，不回答"它是不是恶意"。所有判断都基于文件名、
/// 文件头几个字节和大小 —— 不执行、不加载、不解析实体，所以拿它扫一个来路不明的
/// 目录本身是安全的。
/// </summary>
public sealed class ScanFinding
{
    public string Category { get; init; } = "";   // executable | script | disguised | build-hook | link | oversized | xml-dtd | stray-assembly | hidden
    public string Level { get; init; } = "";      // review | suspicious
    public string Path { get; init; } = "";       // 相对 root
    public string Detail { get; init; } = "";
    public long Bytes { get; init; }
}

public sealed class ScanReport
{
    public string Root { get; init; } = "";
    public int Files { get; set; }
    public long Bytes { get; set; }
    public bool Truncated { get; set; }
    public List<ScanFinding> Findings { get; } = new();

    public string Verdict =>
        Findings.Any(f => f.Level == "suspicious") ? "suspicious"
        : Findings.Count > 0 ? "review"
        : "clean";
}

public static class SecurityScan
{
    private static readonly HashSet<string> ExecutableExt = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".scr", ".com", ".pif", ".msi", ".cpl" };

    private static readonly HashSet<string> ScriptExt = new(StringComparer.OrdinalIgnoreCase)
        { ".ps1", ".psm1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
          ".hta", ".lnk", ".jar", ".py", ".sh", ".reg" };

    // build_mod 会去找这些名字并执行
    private static readonly HashSet<string> BuildHooks = new(StringComparer.OrdinalIgnoreCase)
        { "build.ps1", "build.bat", "build.cmd", "prebuild.ps1", "postbuild.ps1" };

    private const long OversizedBytes = 32L * 1024 * 1024;
    private const long XmlProbeBytes = 8192;
    private const int MaxDepth = 12;

    public static ScanReport Scan(string root, int maxFiles, IEnumerable<string>? ignore = null)
    {
        var report = new ScanReport { Root = root };
        if (!Directory.Exists(root))
        {
            report.Truncated = false;
            return report;
        }

        var ignores = (ignore ?? Enumerable.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToList();

        // 自己递归，不用 RecurseSubdirectories：那个会跟进 junction 目录，
        // 把别的盘或上一层目录再数一遍，文件数和体积都会虚高。
        // 而 AttributesToSkip = ReparsePoint 又会让链接本身整个从结果里消失。
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.None
        };

        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            if (report.Files >= maxFiles) { report.Truncated = true; break; }

            var (dir, depth) = stack.Pop();

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", opts); }
            catch { continue; }

            foreach (var file in files)
            {
                if (report.Files >= maxFiles) { report.Truncated = true; break; }

            FileInfo fi;
            try { fi = new FileInfo(file); } catch { continue; }
            if (!fi.Exists) continue;

            report.Files++;
            report.Bytes += fi.Length;

            var rel = System.IO.Path.GetRelativePath(root, file);
            if (IsIgnored(rel, ignores)) continue;

            var name = fi.Name;
            var ext = fi.Extension;
            var attrs = fi.Attributes;

            // 1) 符号链接 / junction：目标可能在目录外
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                string target = "";
                try { target = fi.LinkTarget ?? ""; } catch { }
                Add(report, "link", "suspicious", rel,
                    "重解析点（符号链接/junction），目标：" + (string.IsNullOrEmpty(target) ? "无法解析" : target), fi.Length);
                continue;   // 不跟随
            }

            // 2) 隐藏/系统属性
            if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                Add(report, "hidden", "review", rel,
                    "带隐藏或系统属性：" + attrs.ToString(), fi.Length);

            // 3) build_mod 会执行的脚本
            if (BuildHooks.Contains(name))
                Add(report, "build-hook", "review", rel,
                    "构建脚本。build_mod 只在模组根执行 build.ps1，且默认已不执行；仍建议先跑 inspect_script 看内容", fi.Length);

            // 4) 可执行 / 脚本扩展名
            if (ExecutableExt.Contains(ext))
            {
                Add(report, "executable", "suspicious", rel, "可执行文件", fi.Length);
                continue;
            }
            if (ScriptExt.Contains(ext))
            {
                Add(report, "script", "review", rel, "脚本或快捷方式", fi.Length);
                continue;
            }

            // 5) 双扩展名：a.jpg.exe、图片名.exe
            var parts = name.Split('.');
            if (parts.Length >= 3 && ExecutableExt.Contains("." + parts[^1]))
                Add(report, "disguised", "suspicious", rel, "多重扩展名，末段是可执行类型", fi.Length);

            // 6) 没有扩展名但其实是 PE
            if (string.IsNullOrEmpty(ext) && LooksLikePe(file))
                Add(report, "disguised", "suspicious", rel, "无扩展名，但文件头是 MZ（PE 可执行）", fi.Length);

            // 7) 体积异常
            if (fi.Length > OversizedBytes)
                Add(report, "oversized", "review", rel, $"{fi.Length / 1024 / 1024} MB，明显大于普通模组资源", fi.Length);

            // 8) XML 里带 DOCTYPE/ENTITY：.NET 默认会拒绝，但值得记一笔
            if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase) && fi.Length <= 1024 * 1024 && HasDtd(file))
                Add(report, "xml-dtd", "review", rel, "XML 里出现 DOCTYPE 或 ENTITY 声明", fi.Length);

            // 9) Assemblies 之外的程序集不会被游戏加载，但会被审计工具读到
            if ((ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".rimunity", StringComparison.OrdinalIgnoreCase))
                && !rel.Contains(@"Assemblies\", StringComparison.OrdinalIgnoreCase))
                Add(report, "stray-assembly", "review", rel,
                    "程序集不在 Assemblies 目录下：游戏不会加载它，但审计会读到", fi.Length);
            }

            if (depth >= MaxDepth) continue;

            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(dir, "*", opts); }
            catch { continue; }

            foreach (var d in dirs)
            {
                var relDir = System.IO.Path.GetRelativePath(root, d);
                if (IsIgnored(relDir, ignores)) continue;

                DirectoryInfo di;
                try { di = new DirectoryInfo(d); } catch { continue; }

                // 目录级 junction：记一笔，但不进去，否则同一个文件会被数两遍
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    string t = "";
                    try { t = di.LinkTarget ?? ""; } catch { }
                    Add(report, "link", "review", relDir + "\\",
                        "目录挂载点（junction/符号链接），未进入以免重复计数。目标：" + (string.IsNullOrEmpty(t) ? "无法解析" : t), 0);
                    continue;
                }

                stack.Push((d, depth + 1));
            }
        }

        return report;
    }

    private static bool IsIgnored(string relPath, List<string> ignores)
    {
        foreach (var pat in ignores)
            if (relPath.Contains(pat, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void Add(ScanReport r, string cat, string level, string path, string detail, long bytes) =>
        r.Findings.Add(new ScanFinding { Category = cat, Level = level, Path = path, Detail = detail, Bytes = bytes });

    private static bool LooksLikePe(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            Span<byte> head = stackalloc byte[2];
            return fs.Read(head) == 2 && head[0] == (byte)'M' && head[1] == (byte)'Z';
        }
        catch { return false; }
    }

    private static bool HasDtd(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            var buf = new byte[Math.Min(XmlProbeBytes, fs.Length)];
            var n = fs.Read(buf, 0, buf.Length);
            var text = Encoding.UTF8.GetString(buf, 0, n);
            return text.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<!ENTITY", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
