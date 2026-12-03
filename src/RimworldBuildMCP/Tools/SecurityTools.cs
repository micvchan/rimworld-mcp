using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using RimworldBuildServer.Services;

namespace RimworldBuildServer.Tools;

[McpServerToolType]
public static class SecurityTools
{
    private static readonly JsonSerializerOptions J = new() { WriteIndented = true };

    [McpServerTool, Description("静态扫描一个目录里除了正常模组内容之外的东西：可执行文件、脚本、多重扩展名伪装、无扩展名的 PE、符号链接/junction、体积异常的文件、带 DTD/ENTITY 的 XML、放在 Assemblies 之外的程序集、隐藏或系统属性。只读文件头和文件名，不执行、不加载、不解析实体，所以扫来路不明的目录本身是安全的。返回 verdict：clean（没发现）、review（有值得看一眼的）、suspicious（有明确可执行或链接类）。")]
    public static string scan_mod(
        [Description("要扫的目录绝对路径。可以是单个模组根，也可以是工坊的 294100 目录或 1.7\\Mods，一次过一遍")] string path,
        [Description("文件数上限，默认 20000，防止误传磁盘根目录时卡死")] int maxFiles = 20000,
        [Description("要跳过的相对路径片段，逗号分隔，不区分大小写。比如 \"Preloader\\FastStartPreloader,P_3742757350\\Native\"。_State\\scan_allow.txt 里的行会自动合并进来，一份放过一次就不用每次传")] string? ignore = null)
    {
        try
        {
            if (!Directory.Exists(path))
                return JsonSerializer.Serialize(new { ok = false, error = "not_found", message = "目录不存在", path }, J);

            var ignores = new List<string>();
            if (!string.IsNullOrWhiteSpace(ignore))
                ignores.AddRange(ignore.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            var allowFile = Path.Combine(RimWorldPaths.Root, "_State", "scan_allow.txt");
            if (File.Exists(allowFile))
                ignores.AddRange(File.ReadAllLines(allowFile)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("#")));

            var report = SecurityScan.Scan(path, Math.Max(1, maxFiles), ignores);
            var byCat = report.Findings
                .GroupBy(f => f.Category)
                .ToDictionary(g => g.Key, g => g.Count());

            return JsonSerializer.Serialize(new
            {
                ok = true,
                root = report.Root,
                files = report.Files,
                bytes = report.Bytes,
                truncated = report.Truncated,
                verdict = report.Verdict,
                ignored = ignores,
                counts = byCat,
                findings = report.Findings
                    .OrderBy(f => f.Level == "suspicious" ? 0 : 1)
                    .ThenBy(f => f.Category)
                    .Take(300)
                    .Select(f => new { category = f.Category, level = f.Level, path = f.Path, bytes = f.Bytes, detail = f.Detail }),
                moreFindings = Math.Max(0, report.Findings.Count - 300),
                note = "这是清单不是判决。disguised（伪装扩展名或无扩展名 PE）与 link（符号链接、junction）最值得先看；executable 表示模组里带了 exe，正常模组极少需要；build-hook 是构建脚本，默认已不执行；stray-assembly 是 Assemblies 外的程序集，游戏不加载它。"
            }, J);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = "scan_failed", message = ex.Message, path }, J);
        }
    }

    [McpServerTool, Description("只体检一个脚本，不执行：算 sha256、行数，标出下载并执行、动态执行、编码命令、超长 base64、进程/服务/注册表操作、反射加载这些写法，以及执行策略、写系统目录、碰凭据路径一类可疑写法。build_mod 在跑 build.ps1 前做的就是这件事，这里可以单独先看。")]
    public static string inspect_script(
        [Description("脚本绝对路径，通常是模组根下的 build.ps1")] string scriptPath)
    {
        try
        {
            var r = ScriptGuard.Inspect(scriptPath);
            if (!r.Exists)
                return JsonSerializer.Serialize(new { ok = false, error = "not_found", message = "文件不存在", scriptPath }, J);

            return JsonSerializer.Serialize(new
            {
                ok = true,
                path = r.Path,
                bytes = r.Bytes,
                lines = r.Lines,
                sha256 = r.Sha256,
                risk = r.Risk,
                summary = ScriptGuard.Summarize(r),
                findings = r.Findings.Select(f => new { level = f.Level, rule = f.Rule, line = f.Line, excerpt = f.Excerpt })
            }, J);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = "inspect_failed", message = ex.Message, scriptPath }, J);
        }
    }

    [McpServerTool, Description("离线静态扫描模组程序集（DLL/.rimunity）里能做坏事的形状：起进程、注册表、网络下载、反射加载、原生网络 API、混淆器痕迹为强信号；删文件、普通网络客户端、解码/压缩、原生系统 API 为弱信号。只读字节做字符串匹配，不加载、不执行、不解析 IL；框架库和前置库自动豁免只计数。命中是形状线索不是判决，混淆/加壳后可能抽不到，可疑项仍要人工看 + 本机 AV 复核；本工具离线运行，不上传任何文件。")]
    public static string scan_dll_behavior(
        [Description("要扫的目录绝对路径。可以是单个模组根、版本 Mods 目录或工坊 content/294100 目录")] string path,
        [Description("程序集数上限，默认 20000，防止误传磁盘根目录时卡死")] int maxDlls = 20000)
    {
        try
        {
            if (!Directory.Exists(path))
                return JsonSerializer.Serialize(new { ok = false, error = "not_found", message = "目录不存在", path }, J);

            var report = DllBehaviorScan.Scan(path, Math.Max(1, maxDlls));

            var withHits = report.Reports.Where(r => r.Hits.Count > 0).ToList();
            var clean = report.Reports.Count - withHits.Count;

            var ordered = withHits
                .OrderByDescending(r => !r.Exempt)
                .ThenByDescending(r => r.StrongCount)
                .ThenByDescending(r => r.WeakCount)
                .ThenBy(r => r.Assembly, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return JsonSerializer.Serialize(new
            {
                ok = true,
                root = report.Root,
                counts = new
                {
                    total = report.DllCount,
                    withHits = withHits.Count,
                    clean,
                    exempt = report.Reports.Count(r => r.Exempt),
                    strongDll = report.StrongDllCount
                },
                reports = ordered.Select(r => new
                {
                    path = r.Path,
                    assembly = r.Assembly,
                    bytes = r.Bytes,
                    sha256 = r.Sha256,
                    exempt = r.Exempt,
                    strong = r.StrongCount,
                    weak = r.WeakCount,
                    hits = r.Hits.Select(h => new
                    {
                        token = h.Token,
                        category = h.Category,
                        description = h.Description,
                        strong = h.Strong
                    })
                }),
                note = "这是形状清单不是判决。强信号（进程/注册表/下载/反射加载/原生网络/混淆器）单列；弱信号只加权不定罪；豁免的框架/前置库命中已剔除出模组结论。字符串匹配对混淆加壳无效，没匹配到不等于干净；可疑文件请交本机 AV 或人工反编译复核。"
            }, J);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = "scan_failed", message = ex.Message, path }, J);
        }
    }
}
