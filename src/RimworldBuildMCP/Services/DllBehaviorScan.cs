using System.Security.Cryptography;
using System.Text;

namespace RimworldBuildServer.Services;

/// <summary>
/// 离线静态体检的一层：把模组程序集里“能做坏事的形状”捞出来。
///
/// 这里不解析 IL、不反编译、不运行，只把 DLL/.rimunity 的字节按两种编码
/// （单字节 Latin1、UTF-16LE）转成字符串，做 token 子串匹配。匹配到的是
/// “形状线索”，不是判决：混淆/加壳后字符串抽不到，规则也覆盖不了新变种；
/// 框架库和前置库自带这些 API 属于正常用途，命中只计数、不算到模组头上。
///
/// 强信号（进程/注册表/下载/反射加载/原生网络/混淆器痕迹）单列证据桶；
/// 弱信号（删文件/普通网络客户端/解码压缩/原生系统 API）只加权，不定罪。
/// 任何一条命中都不能单独定高危，最终仍要人工看 + 本机 AV 复核。
/// </summary>
public sealed class BehaviorRule
{
    public string Token { get; init; } = "";
    public string Category { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Strong { get; init; }
}

public sealed class BehaviorHit
{
    public string Token { get; init; } = "";
    public string Category { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Strong { get; init; }
}

public sealed class DllReport
{
    public string Path { get; init; } = "";
    public string Assembly { get; init; } = "";
    public long Bytes { get; init; }
    public string Sha256 { get; set; } = "";
    public bool Exempt { get; init; }
    public List<BehaviorHit> Hits { get; } = new();
    public int StrongCount => Hits.Count(h => h.Strong);
    public int WeakCount => Hits.Count(h => !h.Strong);
}

public sealed class BehaviorReport
{
    public string Root { get; init; } = "";
    public int DllCount { get; set; }
    public List<DllReport> Reports { get; } = new();

    /// <summary>非豁免、且至少有一条强信号的程序集数。</summary>
    public int StrongDllCount => Reports.Count(r => !r.Exempt && r.StrongCount > 0);
}

public static class DllBehaviorScan
{
    private const long MaxDllBytes = 96L * 1024 * 1024;

    private static readonly BehaviorRule[] Rules =
    {
        // ---- 强信号：单一出现就值得人工看，仍不能单独定高危 ----
        new() { Token = "System.Diagnostics.Process", Category = "进程", Description = "可启动外部进程", Strong = true },
        new() { Token = "ProcessStartInfo",           Category = "进程", Description = "可启动外部进程", Strong = true },
        new() { Token = "Environment.Exit",           Category = "进程", Description = "可直接结束游戏进程", Strong = true },
        new() { Token = "RegistryKey",                Category = "系统", Description = "读写注册表", Strong = true },
        new() { Token = "DownloadString",             Category = "网络", Description = "从网络拉取内容", Strong = true },
        new() { Token = "DownloadFile",               Category = "网络", Description = "从网络下载文件", Strong = true },
        new() { Token = "wininet.dll",                Category = "网络", Description = "原生网络 API", Strong = true },
        new() { Token = "urlmon.dll",                 Category = "网络", Description = "原生网络 API", Strong = true },
        new() { Token = "Assembly.Load",              Category = "加载", Description = "运行时动态加载程序集", Strong = true },
        new() { Token = "ConfuserEx",                  Category = "混淆", Description = "ConfuserEx 混淆痕迹", Strong = true },
        new() { Token = ".NET Reactor",               Category = "混淆", Description = ".NET Reactor 痕迹", Strong = true },
        new() { Token = "Eazfuscator",                Category = "混淆", Description = "Eazfuscator 痕迹", Strong = true },
        new() { Token = "SmartAssembly",              Category = "混淆", Description = "SmartAssembly 痕迹", Strong = true },
        new() { Token = "Dotfuscator",               Category = "混淆", Description = "Dotfuscator 痕迹", Strong = true },

        // ---- 弱信号：库/前置/兼容模组也常见，只加权计数，不定罪 ----
        new() { Token = "Directory.Delete",          Category = "文件", Description = "可删除目录", Strong = false },
        new() { Token = "File.Delete",                Category = "文件", Description = "可删除文件", Strong = false },
        new() { Token = "File.WriteAllBytes",         Category = "文件", Description = "可写二进制文件", Strong = false },
        new() { Token = "WebClient",                   Category = "网络", Description = "普通网络客户端", Strong = false },
        new() { Token = "HttpClient",                 Category = "网络", Description = "普通网络客户端", Strong = false },
        new() { Token = "FromBase64String",           Category = "加载", Description = "可解码内嵌载荷", Strong = false },
        new() { Token = "GZipStream",                 Category = "加载", Description = "压缩/解压数据流", Strong = false },
        new() { Token = "DeflateStream",              Category = "加载", Description = "压缩/解压数据流", Strong = false },
        new() { Token = "advapi32.dll",               Category = "原生", Description = "原生系统 API", Strong = false },
        new() { Token = "kernel32.dll",               Category = "原生", Description = "原生内核 API", Strong = false },
        new() { Token = "shell32.dll",                Category = "原生", Description = "Shell API", Strong = false },
    };

    // 打包进 Assemblies 的基础库/引擎依赖：它们出现进程/网络/删除行为是正常的，
    // 把命中算到模组头上会制造大量误报；统一豁免，只做计数展示。
    private static readonly string[] ExemptPrefixes =
    {
        "0harmony", "lib.harmony", "harmony", "mscorlib", "netstandard", "system.",
        "mono.", "microsoft.", "unityengine.", "unity.", "assembly-csharp",
        "naudio", "newtonsoft.", "fsharp.core", "icsharpcode.", "ion.zip",
        "dotnetzip", "jetbrains.annotations", "steamworks."
    };

    private static readonly HashSet<string> CodeExt = new(StringComparer.OrdinalIgnoreCase)
        { ".dll", ".rimunity" };

    public static BehaviorReport Scan(string root, int maxDlls)
    {
        var report = new BehaviorReport { Root = root };
        if (!Directory.Exists(root)) return report;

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
            if (report.Reports.Count >= maxDlls) break;
            var (dir, _) = stack.Pop();

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", opts); }
            catch { continue; }

            foreach (var file in files)
            {
                if (report.Reports.Count >= maxDlls) break;

                FileInfo fi;
                try { fi = new FileInfo(file); } catch { continue; }
                if (!fi.Exists) continue;
                if (!CodeExt.Contains(fi.Extension)) continue;
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                report.Reports.Add(ScanOne(file, fi));
            }

            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(dir, "*", opts); }
            catch { continue; }

            foreach (var d in dirs)
            {
                DirectoryInfo di;
                try { di = new DirectoryInfo(d); } catch { continue; }
                // 不跟进 junction/符号链接，避免把别的盘或上层目录再扫一遍
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                stack.Push((d, 0));
            }
        }

        report.DllCount = report.Reports.Count;
        return report;
    }

    private static DllReport ScanOne(string file, FileInfo fi)
    {
        var asm = Path.GetFileNameWithoutExtension(file);
        var rep = new DllReport
        {
            Path = file,
            Assembly = asm,
            Bytes = fi.Length,
            Exempt = IsExempt(asm)
        };

        if (fi.Length > MaxDllBytes) return rep;

        byte[] bytes;
        try { bytes = File.ReadAllBytes(file); }
        catch { return rep; }

        try { rep.Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(); }
        catch { /* 哈希失败不阻断规则扫描 */ }

        var latin1 = Latin1(bytes);
        var utf16 = Utf16Le(bytes);

        foreach (var rule in Rules)
        {
            if (latin1.Contains(rule.Token, StringComparison.Ordinal)
                || utf16.Contains(rule.Token, StringComparison.Ordinal))
            {
                rep.Hits.Add(new BehaviorHit
                {
                    Token = rule.Token,
                    Category = rule.Category,
                    Description = rule.Description,
                    Strong = rule.Strong
                });
            }
        }

        return rep;
    }

    private static bool IsExempt(string assembly)
    {
        var name = assembly.ToLowerInvariant();
        return ExemptPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    // 单字节编码：0–255 直接映射到 U+0000–U+00FF（等价 ISO-8859-1）。
    // 规则 token 都是 ASCII，这样不依赖 CodePages 编码提供程序。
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
