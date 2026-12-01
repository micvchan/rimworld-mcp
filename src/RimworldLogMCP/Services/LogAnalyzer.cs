using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RimworldLogServer.Services;

public sealed class LogSignature
{
    public string Id { get; set; } = "";
    public string Level { get; set; } = "info";
    public string Headline { get; set; } = "";
    public string Key { get; set; } = "";
    public int Count { get; set; }
    public int FirstLine { get; set; }
    public int LastLine { get; set; }
    public string? FirstTime { get; set; }
    public string? LastTime { get; set; }
    public List<string> Sample { get; set; } = new();
    public string? Ref { get; set; }

    public string? Mod { get; set; }
    public string? PackageId { get; set; }
    public string? Confidence { get; set; }
    public string? Evidence { get; set; }
    public bool Active { get; set; } = true;
}

public static class LogAnalyzer
{
    private static readonly Regex Numbers = new(@"\d+(?:\.\d+)?", RegexOptions.Compiled);
    private static readonly Regex LongHex = new(@"\b[0-9a-fA-F]{8,}\b", RegexOptions.Compiled);
    private static readonly Regex GuidRx = new(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.Compiled);
    private static readonly Regex WindowsPath = new(@"[A-Za-z]:\\[^\s'\""]+", RegexOptions.Compiled);
    private static readonly Regex WhiteSpace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TypeToken = new(@"\b[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*){1,7}\b", RegexOptions.Compiled);
    private static readonly Regex ExceptionName = new(@"\b[A-Za-z_][\w.]*(?:Exception|Error)\b", RegexOptions.Compiled);
    private static readonly Regex FrameMethod = new(@"^\s*at\s+(.+?)\(", RegexOptions.Compiled);

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "System.Object", "System.String", "System.Int32", "System.Boolean", "System.Void",
        "System.Collections.Generic", "System.Linq", "System.Threading", "System.Reflection",
        "System.Runtime.CompilerServices", "System.Type", "netstandard", "mscorlib"
    };

    public static string Normalize(string headline, IEnumerable<string> detail)
    {
        var s = GuidRx.Replace(headline, "<guid>");
        s = LongHex.Replace(s, "<hex>");
        s = WindowsPath.Replace(s, "<path>");
        s = Numbers.Replace(s, "#");
        s = WhiteSpace.Replace(s, " ").Trim();

        var frame = detail.Select(d => FrameMethod.Match(d)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        if (!string.IsNullOrEmpty(frame))
        {
            frame = Numbers.Replace(frame, "#");
            frame = frame.Length > 90 ? frame[..90] : frame;
            s += " @ " + frame;
        }
        return s.Length > 260 ? s[..260] : s;
    }

    public static string HashId(string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
    }

    public static List<LogSignature> Summarize(LogFile log, ModIndex? index, string minLevel = "warning")
    {
        var map = new Dictionary<string, LogSignature>(StringComparer.Ordinal);
        foreach (var e in log.Entries)
        {
            if (minLevel == "error" && e.Level != "error") continue;
            if (minLevel == "warning" && e.Level == "info") continue;

            var refId = ExtractRef(e.Detail);
            var key = Normalize(e.Headline, e.Detail) + (refId != null ? " |ref:" + refId : "");
            if (!map.TryGetValue(key, out var sig))
            {
                sig = new LogSignature
                {
                    Id = HashId(key),
                    Key = key,
                    Level = e.Level,
                    Headline = e.Headline.Length > 300 ? e.Headline[..300] : e.Headline,
                    FirstLine = e.Line,
                    FirstTime = e.Time,
                    Ref = refId,
                    Sample = e.Detail.Take(6).ToList()
                };
                map[key] = sig;
            }
            sig.Count++;
            sig.LastLine = e.Line;
            sig.LastTime = e.Time ?? sig.LastTime;
        }

        var list = map.Values.OrderByDescending(s => s.Level == "error").ThenByDescending(s => s.Count).ToList();
        if (index != null) foreach (var s in list) Attribute(s, index);
        return list;
    }

    public static void Attribute(LogSignature sig, ModIndex index)
    {
        var votes = new Dictionary<string, (ModInfo mod, int score, string evidence, string conf)>(StringComparer.OrdinalIgnoreCase);
        var vanillaHit = false;

        var text = sig.Headline + "\n" + string.Join("\n", sig.Sample);
        foreach (Match m in TypeToken.Matches(text))
        {
            var token = m.Value;
            if (NoiseTokens.Contains(token)) continue;
            if (token.Count(c => c == '.') > 5) continue;
            // 框架/BCL 类型不参与归因，否则任何 System.ArgumentException 都会被判成「原版自身」
            if (token.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase)) continue;

            var r = index.Resolve(token);
            if (r.Verdict == "vanilla") { vanillaHit = true; continue; }
            if (r.Mod == null) continue;

            var score = r.Confidence switch { "high" => 3, "medium" => 2, _ => 1 };
            if (votes.TryGetValue(r.Mod.PackageId, out var old))
                votes[r.Mod.PackageId] = (r.Mod, old.score + score, old.evidence, old.conf);
            else
                votes[r.Mod.PackageId] = (r.Mod, score, $"{token} → {r.Evidence}", r.Confidence);
        }

        if (votes.Count == 0)
        {
            sig.Mod = vanillaHit ? "（原版/引擎自身）" : null;
            sig.Confidence = vanillaHit ? "medium" : "low";
            sig.Evidence = vanillaHit
                ? "报错类型全部属于原版命名空间"
                : sig.Ref != null ? $"栈被 RimWorld 去重（Ref {sig.Ref}），需查该 ref 的首次出现" : "无法归因";
            return;
        }

        var best = votes.Values.OrderByDescending(v => v.score).First();
        sig.Mod = string.IsNullOrEmpty(best.mod.Name) ? best.mod.PackageId : best.mod.Name;
        sig.PackageId = best.mod.PackageId;
        sig.Active = best.mod.Active;
        sig.Confidence = best.score >= 3 ? "high" : best.score >= 2 ? "medium" : "low";
        sig.Evidence = best.evidence;
        if (best.mod.PackageId.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            sig.Mod = "[本地] " + sig.Mod;
    }

    public sealed class DiffResult
    {
        public List<LogSignature> Added { get; set; } = new();
        public List<LogSignature> Removed { get; set; } = new();
        public List<(LogSignature before, LogSignature after)> Changed { get; set; } = new();
    }

    public static DiffResult Diff(List<LogSignature> before, List<LogSignature> after)
    {
        var a = before.ToDictionary(s => s.Key, StringComparer.Ordinal);
        var b = after.ToDictionary(s => s.Key, StringComparer.Ordinal);
        var result = new DiffResult();

        foreach (var kv in b)
            if (!a.ContainsKey(kv.Key)) result.Added.Add(kv.Value);

        foreach (var kv in a)
            if (!b.ContainsKey(kv.Key)) result.Removed.Add(kv.Value);
            else if (b[kv.Key].Count != kv.Value.Count) result.Changed.Add((kv.Value, b[kv.Key]));

        result.Added = result.Added.OrderByDescending(s => s.Count).ToList();
        result.Removed = result.Removed.OrderByDescending(s => s.Count).ToList();
        result.Changed = result.Changed.OrderByDescending(p => Math.Abs(p.after.Count - p.before.Count)).ToList();
        return result;
    }

    private static readonly Regex RefLine = new(@"\[Ref ([0-9A-Fa-f]{6,})\]", RegexOptions.Compiled);

    public static string? ExtractRef(IEnumerable<string> detail)
    {
        foreach (var d in detail)
        {
            var m = RefLine.Match(d);
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        }
        return null;
    }

    public static string? ExtractExceptionName(string headline)
    {
        var m = ExceptionName.Match(headline);
        return m.Success ? m.Value : null;
    }
}

