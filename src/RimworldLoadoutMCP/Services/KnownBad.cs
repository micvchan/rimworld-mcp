using System.Text.Json;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 本机手工维护的已知坏样本台账（与 build MCP 读同一份 <c>_State\known-bad.json</c>）：
/// 文件 SHA-256、工坊 ID、packageId。清单只存本机、不入库不外传；命中只做标记，
/// 不能单凭台账定罪。清单缺失/为空/损坏时按空清单处理，不报错。
/// </summary>
public static class KnownBad
{
    private sealed class Entry
    {
        public string Note { get; set; } = "";
    }

    private sealed class List
    {
        public Dictionary<string, Entry> Sha256 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Entry> WorkshopIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Entry> PackageIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static string PathFor(string root) =>
        Path.Combine(root, "_State", "known-bad.json");

    private static List Load(string root)
    {
        try
        {
            var path = PathFor(root);
            if (!File.Exists(path)) return new List();
            return JsonSerializer.Deserialize<List>(File.ReadAllText(path)) ?? new List();
        }
        catch
        {
            return new List();
        }
    }

    public static string? PackageNote(string root, string? packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return null;
        return Load(root).PackageIds.TryGetValue(packageId.Trim().ToLowerInvariant(), out var e) ? e.Note : null;
    }

    public static string? WorkshopNote(string root, string? workshopId)
    {
        if (string.IsNullOrWhiteSpace(workshopId)) return null;
        return Load(root).WorkshopIds.TryGetValue(workshopId.Trim(), out var e) ? e.Note : null;
    }
}
