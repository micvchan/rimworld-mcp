using System.Text.Json;

namespace RimworldBuildServer.Services;

/// <summary>
/// 本机手工维护的已知坏样本台账：文件 SHA-256、工坊 ID、packageId。
///
/// 这份清单只存在本机 <c>_State\known-bad.json</c>，不随仓库入库、不外传；
/// 它是人工复核后登记的线索，不是自动采集的威胁情报。命中只做标记，
/// 仍要结合行为形状与本机 AV 复核，不能单凭台账定罪。
///
/// 清单缺失、为空或解析失败时一律按空清单处理，不报错、不阻断扫描。
/// </summary>
public sealed class KnownBadEntry
{
    public string Note { get; set; } = "";
}

public sealed class KnownBadList
{
    public Dictionary<string, KnownBadEntry> Sha256 { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, KnownBadEntry> WorkshopIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, KnownBadEntry> PackageIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class KnownBad
{
    private static KnownBadList? _cache;
    private static DateTime _stamp;

    private static string? ListPath()
    {
        try { return Path.Combine(RimWorldPaths.Root, "_State", "known-bad.json"); }
        catch { return null; }
    }

    private static KnownBadList Load()
    {
        var path = ListPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new KnownBadList();

        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_cache != null && stamp == _stamp) return _cache;

            var doc = JsonSerializer.Deserialize<KnownBadList>(File.ReadAllText(path));
            _stamp = stamp;
            return _cache = doc ?? new KnownBadList();
        }
        catch
        {
            // 清单损坏不等于扫描失败：按空清单继续，避免一份坏文件把体检全卡住
            return new KnownBadList();
        }
    }

    public static string? HashNote(string? sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        return Load().Sha256.TryGetValue(sha256.Trim().ToLowerInvariant(), out var e) ? e.Note : null;
    }

    public static string? WorkshopNote(string? workshopId)
    {
        if (string.IsNullOrWhiteSpace(workshopId)) return null;
        return Load().WorkshopIds.TryGetValue(workshopId.Trim(), out var e) ? e.Note : null;
    }

    public static string? PackageNote(string? packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return null;
        return Load().PackageIds.TryGetValue(packageId.Trim().ToLowerInvariant(), out var e) ? e.Note : null;
    }

    public static int Count => Load().Sha256.Count + Load().WorkshopIds.Count + Load().PackageIds.Count;
}
