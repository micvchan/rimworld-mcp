using System.Text;
using System.Text.RegularExpressions;
using ZstdSharp;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 旧存档迁移：把 1.6 存档改成能在 1.7 引擎 + 改名后的模组集下载入。
/// 只做三件确定的事：改 gameVersion、重绑 modIds（老 id → 同源新 id）、回读校验。
/// 不碰存档正文里的 Def 引用——那部分要靠补 placeholder Def，属于下一步。
/// </summary>
public static class SaveUpgrade
{
    public sealed class Plan
    {
        public string Path { get; set; } = "";
        public bool Compressed { get; set; }
        public string OriginalGameVersion { get; set; } = "";
        public string TargetGameVersion { get; set; } = "";
        public int ModCount { get; set; }
        public List<(string Old, string New, string Why)> Remaps { get; } = new();
        public List<string> Unresolved { get; } = new();
        public long SizeBytes { get; set; }
    }

    /// <summary>读 .rws：兼容 zstd 帧和未压缩的明文 XML 两种格式。</summary>
    public static (string Text, bool Compressed) Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length > 4 && data[0] == 0x28 && data[1] == 0xB5 && data[2] == 0x2F && data[3] == 0xFD)
        {
            using var ms = new MemoryStream(data);
            using var ds = new DecompressionStream(ms);
            using var outMs = new MemoryStream();
            ds.CopyTo(outMs);
            return (Encoding.UTF8.GetString(outMs.ToArray()), true);
        }
        return (Encoding.UTF8.GetString(data), false);
    }

    public static byte[] Write(string text, bool compressed)
    {
        var raw = Encoding.UTF8.GetBytes(text);
        if (!compressed) return raw;

        // 用 Compressor.Wrap 而不是流式写：它会带上 frame content size，
        // 和 RimWorld 自己写出的 .rws 帧头一致（FHD 0x80），兼容性最稳。
        using var compressor = new Compressor(3);
        return compressor.Wrap(raw).ToArray();
    }

    /// <summary>把旧 packageId 映射到本机的同源新 packageId（同名改名、前缀/后缀变更）。</summary>
    public static string? MapId(string oldId, LoadoutCatalog cat, Dictionary<string, string> manual)
    {
        if (manual.TryGetValue(oldId, out var manualNew) && !string.IsNullOrWhiteSpace(manualNew))
            return manualNew;

        if (cat.ByPackage(oldId) != null) return null;   // 本机就是这个 id，不用改

        var a = Compact(oldId);
        if (a.Length < 6) return null;

        var hit = cat.Mods.FirstOrDefault(m =>
        {
            var b = Compact(m.PackageId);
            return b.Length >= 6 && b != a && (b.Contains(a, StringComparison.Ordinal) || a.Contains(b, StringComparison.Ordinal));
        });
        return hit?.PackageId;
    }

    private static string Compact(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (var c in id.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    public static Plan BuildPlan(string path, string targetGameVersion, LoadoutCatalog cat, Dictionary<string, string> manual)
    {
        var (text, compressed) = Read(path);
        var plan = new Plan
        {
            Path = path,
            Compressed = compressed,
            SizeBytes = new FileInfo(path).Length,
            TargetGameVersion = targetGameVersion
        };

        var gv = Regex.Match(text, "<gameVersion>([^<]*)</gameVersion>");
        plan.OriginalGameVersion = gv.Success ? gv.Groups[1].Value : "";

        var block = Regex.Match(text, "<modIds>([\\s\\S]*?)</modIds>");
        if (!block.Success) return plan;

        var ids = Regex.Matches(block.Groups[1].Value, "<li>([^<]+)</li>")
            .Select(m => m.Groups[1].Value.Trim())
            .Where(x => x.Length > 0)
            .ToList();
        plan.ModCount = ids.Count;

        foreach (var id in ids)
        {
            if (id.StartsWith("ludeon.", StringComparison.OrdinalIgnoreCase)) continue;  // 核心与 DLC 恒在
            var mapped = MapId(id, cat, manual);
            if (mapped != null) plan.Remaps.Add((id, mapped, "同源改名"));
            else if (cat.ByPackage(id) == null) plan.Unresolved.Add(id);
        }
        return plan;
    }

    /// <summary>按 plan 改文本：替换 gameVersion 和 modIds 里的条目，其余内容一字不动。</summary>
    public static string ApplyText(string text, Plan plan)
    {
        if (!string.IsNullOrWhiteSpace(plan.TargetGameVersion))
            text = Regex.Replace(text, "<gameVersion>[^<]*</gameVersion>",
                $"<gameVersion>{plan.TargetGameVersion}</gameVersion>", RegexOptions.None, TimeSpan.FromSeconds(5));

        if (plan.Remaps.Count == 0) return text;

        var map = plan.Remaps
            .GroupBy(r => r.Old, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().New, StringComparer.OrdinalIgnoreCase);

        return Regex.Replace(text, "<modIds>([\\s\\S]*?)</modIds>", m =>
        {
            var inner = m.Groups[1].Value;
            var replaced = Regex.Replace(inner, "<li>([^<]+)</li>", li =>
            {
                var id = li.Groups[1].Value.Trim();
                return map.TryGetValue(id, out var nv) ? $"<li>{nv}</li>" : li.Value;
            });
            return "<modIds>" + replaced + "</modIds>";
        }, RegexOptions.None, TimeSpan.FromSeconds(5));
    }

    /// <summary>写回：先备份原文件，再按原格式写，最后回读校验。</summary>
    public static (string Backup, string Verify) Commit(string path, Plan plan)
    {
        var (text, compressed) = Read(path);
        var newText = ApplyText(text, plan);

        var backup = path + ".bak-before-upgrade";
        File.Copy(path, backup, true);

        File.WriteAllBytes(path, Write(newText, compressed));

        var (check, _) = Read(path);
        var gv = Regex.Match(check, "<gameVersion>([^<]*)</gameVersion>").Groups[1].Value;
        var block = Regex.Match(check, "<modIds>([\\s\\S]*?)</modIds>");
        var bad = plan.Remaps
            .Where(r => Regex.IsMatch(block.Groups[1].Value, "<li>" + Regex.Escape(r.Old) + "</li>"))
            .Select(r => r.Old)
            .ToList();

        return (backup, bad.Count == 0
            ? $"校验通过：gameVersion={gv}，{plan.Remaps.Count} 条 id 已重绑"
            : $"校验失败：{bad.Count} 条旧 id 仍在（{string.Join(",", bad.Take(5))}）");
    }
}
