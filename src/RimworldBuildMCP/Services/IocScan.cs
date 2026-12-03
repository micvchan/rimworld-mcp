using System.Security.Cryptography;
using System.Text;

namespace RimworldBuildServer.Services;

/// <summary>
/// 目录级 IOC 提取：遍历程序集（DLL/.rimunity）与运行时脚本，把里面写过的
/// URL / IPv4 / Telegram / Discord webhook 等外联痕迹汇总出来。离线只读，不联网
/// 查信誉；良性域名只压噪音，不是安全背书。命中是线索，不是判决。
/// </summary>
public sealed class IocFileReport
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string Sha256 { get; set; } = "";
    public List<IocEntry> Entries { get; } = new();
    public int SuspiciousCount => Entries.Count(e => !e.Benign);
}

public sealed class IocReport
{
    public string Root { get; init; } = "";
    public int FileCount { get; set; }
    public List<IocFileReport> Files { get; } = new();
    public int SuspiciousFileCount => Files.Count(f => f.SuspiciousCount > 0);
}

public static class IocScan
{
    private const long MaxBytes = 96L * 1024 * 1024;

    private static readonly HashSet<string> CodeExt = new(StringComparer.OrdinalIgnoreCase)
        { ".dll", ".rimunity" };

    private static readonly HashSet<string> ScriptExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".psm1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".py", ".sh", ".reg"
    };

    public static IocReport Scan(string root, int maxFiles)
    {
        var report = new IocReport { Root = root };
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
            if (report.Files.Count >= maxFiles) break;
            var dir = stack.Pop();

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", opts); }
            catch { continue; }

            foreach (var file in files)
            {
                if (report.Files.Count >= maxFiles) break;

                FileInfo fi;
                try { fi = new FileInfo(file); } catch { continue; }
                if (!fi.Exists) continue;
                if (fi.Length > MaxBytes) continue;
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (!CodeExt.Contains(fi.Extension) && !ScriptExt.Contains(fi.Extension)) continue;

                report.Files.Add(ScanOne(file, fi));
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

        report.FileCount = report.Files.Count;
        return report;
    }

    private static IocFileReport ScanOne(string file, FileInfo fi)
    {
        var rep = new IocFileReport { Path = file, Name = fi.Name };

        byte[] bytes;
        try { bytes = File.ReadAllBytes(file); }
        catch { return rep; }

        try { rep.Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(); }
        catch { }

        bool isCode = CodeExt.Contains(fi.Extension);
        IEnumerable<string> texts = isCode
            ? new[] { Latin1(bytes), Utf16Le(bytes) }
            : new[] { ReadScriptText(bytes) };

        rep.Entries.AddRange(IocExtractor.Extract(texts));
        return rep;
    }

    private static string ReadScriptText(byte[] bytes)
    {
        try { return Encoding.UTF8.GetString(bytes); }
        catch { return Latin1(bytes); }
    }

    private static string Latin1(byte[] bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++) chars[i] = (char)bytes[i];
        return new string(chars);
    }

    private static string Utf16Le(byte[] bytes)
    {
        var pairs = bytes.Length / 2;
        var chars = new char[pairs];
        for (var i = 0; i < pairs; i++)
            chars[i] = (char)(bytes[i * 2] | bytes[i * 2 + 1] << 8);
        return new string(chars);
    }
}
