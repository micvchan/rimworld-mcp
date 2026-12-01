using System.Text;
using System.Text.Json;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 「旧版本模组升到 1.7」的升级体检。
/// 数据来源全部是本地已有的产物：
///   - LoadoutCatalog：packageId / 声明版本 / LoadFolders / 目录
///   - _State\build\audit_&lt;ver&gt;.csv：每个 DLL 在目标版本下的 API 检查结果（missing_type / missing_member / signature_mismatch …）
/// 只读不写，用来回答「我这一堆老模组，哪些能直接升、哪些要补丁、哪些没救」。
/// </summary>
public static class CompatPlan
{
    public sealed class DllAudit
    {
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public int MaxErrors { get; set; }
        public int Builds { get; set; }
        public Dictionary<string, int> ByCode { get; set; } = new();
        public string Dll { get; set; } = "";
    }

    public sealed class Row
    {
        public string PackageId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Dir { get; set; } = "";
        public List<string> SupportedVersions { get; set; } = new();
        public bool DeclaresTarget { get; set; }
        public bool HasTargetDir { get; set; }
        public bool HasLoadFolders { get; set; }
        public bool HasTargetFolderSection { get; set; }
        public bool HasDll { get; set; }
        public bool Audited { get; set; }
        public int DllErrors { get; set; }
        public int AuditBuilds { get; set; }
        public int MaxErrors { get; set; }
        public Dictionary<string, int> ByCode { get; set; } = new();
        public string Grade { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    /// <summary>目标版本下属于"硬缺失"的错误码：类型/成员在 1.7 里根本不存在，运行时必炸。</summary>
    private static readonly string[] HardCodes = { "missing_type", "missing_member", "harmony_missing_type" };

    /// <summary>签名漂移类：类型还在但方法签名变了，只有当代码真的调到才会炸，属于"要实测"。</summary>
    private static readonly string[] SoftCodes = { "signature_mismatch", "parameter_type_mismatch" };

    public static string CsvPath(string root, string version) =>
        Path.Combine(root, "_State", "build", $"audit_{version}.csv");

    /// <summary>
    /// 解析 audit CSV：packageId → DLL 审计汇总。列序 errors,warnings,byCode,packageId,mod,dll
    /// 同一个 packageId 常有多条记录（模组自带的 1.5/1.6/1.7 多套构建，或工坊副本 + 本地副本）。
    /// 这里取「errors 最小的那条」作为代表——只要有一个构建能在目标版本跑通，就算这个模组可升；
    /// 同时记录最高错误数，方便看出"另一套构建是坏的"。
    /// </summary>
    public static Dictionary<string, DllAudit> ReadAudit(string root, string version)
    {
        var map = new Dictionary<string, DllAudit>(StringComparer.OrdinalIgnoreCase);
        var path = CsvPath(root, version);
        if (!File.Exists(path)) return map;

        foreach (var line in File.ReadLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = SplitCsv(line);
            if (cols.Count < 6) continue;

            if (!int.TryParse(cols[0], out var errors) || !int.TryParse(cols[1], out var warnings)) continue;
            var pkg = cols[3].Trim();
            if (pkg.Length == 0) continue;

            var codes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in cols[2].Split(new[] { ' ', ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length != 2 || !int.TryParse(kv[1], out var n)) continue;
                codes.TryGetValue(kv[0], out var old);
                codes[kv[0]] = old + n;
            }

            if (!map.TryGetValue(pkg, out var acc))
            {
                acc = new DllAudit
                {
                    Errors = errors,
                    Warnings = warnings,
                    ByCode = codes,
                    Dll = cols[5].Trim(),
                    Builds = 1,
                    MaxErrors = errors
                };
                map[pkg] = acc;
                continue;
            }

            acc.Builds++;
            acc.MaxErrors = Math.Max(acc.MaxErrors, errors);
            if (errors < acc.Errors)
            {
                acc.Errors = errors;
                acc.Warnings = warnings;
                acc.ByCode = codes;
                acc.Dll = cols[5].Trim();
            }
        }
        return map;
    }

    public static List<Row> Build(IEnumerable<ModMeta> mods, string root, string version)
    {
        var audit = ReadAudit(root, version);
        var rows = new List<Row>();

        foreach (var m in mods)
        {
            var row = new Row
            {
                PackageId = m.PackageId,
                Name = m.Name,
                Folder = m.Folder,
                Dir = m.Dir,
                SupportedVersions = m.SupportedVersions,
                DeclaresTarget = m.SupportedVersions.Count == 0 || m.SupportedVersions.Contains(version),
                HasLoadFolders = m.HasLoadFolders,
                HasTargetFolderSection = m.HasTargetFolders
            };

            try { row.HasTargetDir = Directory.Exists(Path.Combine(m.Dir, version)); } catch { }

            row.HasDll = HasAnyAssembly(m.Dir);
            if (row.HasDll && audit.TryGetValue(m.PackageId, out var a))
            {
                row.Audited = true;
                row.DllErrors = a.Errors;
                row.AuditBuilds = a.Builds;
                row.MaxErrors = a.MaxErrors;
                row.ByCode = a.ByCode;
            }

            Grade(row, version);
            rows.Add(row);
        }

        return rows.OrderBy(r => GradeRank(r.Grade)).ThenBy(r => r.Name).ToList();
    }

    private static bool HasAnyAssembly(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories)
                .Any(f =>
                {
                    var name = Path.GetFileName(f);
                    return !name.Equals("0Harmony.dll", StringComparison.OrdinalIgnoreCase)
                           && !name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                           && !name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
                           && !name.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase);
                });
        }
        catch { return false; }
    }

    private static void Grade(Row row, string version)
    {
        var hard = row.ByCode.Where(kv => HardCodes.Contains(kv.Key)).Sum(kv => kv.Value);
        var soft = row.ByCode.Where(kv => SoftCodes.Contains(kv.Key)).Sum(kv => kv.Value);

        if (row.DeclaresTarget)
        {
            row.Grade = "ready";
            row.Reason = hard > 0
                ? $"About 已声明支持 {version}，但 DLL 仍有 {hard} 处硬缺失（作者可能只改了 About）"
                : $"About 已声明支持 {version}";
            return;
        }

        if (!row.HasDll)
        {
            if (row.HasTargetDir)
            {
                row.Grade = "xml_versioned";
                row.Reason = $"纯 XML 模组，已有 {version} 目录；补一个 LoadFolders.xml 指向它即可";
            }
            else
            {
                row.Grade = "xml_only";
                row.Reason = "纯 XML/Def 模组，没有 DLL；通常只需在 About 里补 supportedVersions 和 1.7 目录映射";
            }
            return;
        }

        if (hard > 0)
        {
            row.Grade = "dll_broken";
            row.Reason = $"DLL 引用了 {version} 里不存在的类型/成员 {hard} 处（{TopCodes(row.ByCode, HardCodes)}）；需要作者更新或做兼容补丁";
            return;
        }

        if (!row.Audited)
        {
            row.Grade = "dll_unaudited";
            row.Reason = $"有 DLL 但没有 {version} 的审计记录；先跑 audit_mods 才能判断，别直接当成能升";
            return;
        }

        if (soft > 0)
        {
            row.Grade = "dll_risky";
            row.Reason = $"结构在但签名有漂移 {soft} 处（{TopCodes(row.ByCode, SoftCodes)}），只有实际调用到的路径才会炸，必须实测";
            return;
        }

        row.Grade = "dll_clean";
        row.Reason = $"DLL 在 {version} 下没有 API 冲突（审计未命中任何错误码）";
    }

    private static string TopCodes(Dictionary<string, int> byCode, string[] keys)
    {
        var parts = keys.Where(byCode.ContainsKey).Select(k => $"{k}={byCode[k]}").ToList();
        return string.Join(" ", parts);
    }

    public static int GradeRank(string grade) => grade switch
    {
        "ready" => 0,
        "dll_clean" => 1,
        "xml_versioned" => 2,
        "xml_only" => 3,
        "dll_risky" => 4,
        "dll_unaudited" => 5,
        "dll_broken" => 6,
        _ => 7
    };

    public static string GradeLabel(string grade) => grade switch
    {
        "ready" => "已支持目标版本",
        "dll_clean" => "可直接升（DLL 干净）",
        "xml_versioned" => "可直接升（补 LoadFolders）",
        "xml_only" => "大概率可升（纯 XML）",
        "dll_risky" => "要实测（签名漂移）",
        "dll_unaudited" => "待审计（有 DLL）",
        "dll_broken" => "升不了（硬缺失）",
        _ => "未知"
    };

    private static List<string> SplitCsv(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (c == ',' && !quoted) { result.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        result.Add(sb.ToString());
        return result;
    }
}
