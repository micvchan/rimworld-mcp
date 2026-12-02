namespace RimworldLoadoutServer.Services;

/// <summary>
/// 一条公开警告线索：论坛 / 帖子 / 工坊评论里点名作者、SteamID 或模组的内容。
/// 只留存来源、日期、摘录和链接，不核实说法是否属实。
/// </summary>
public sealed class WorkshopWarning
{
    public string Source { get; set; } = "";
    public string Date { get; set; } = "";
    public string Note { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>
/// 工坊联网元数据快照。对应设计稿 docs/workshop-enrichment.md。
/// 字段拿不到时留空（null / 空集合），由调用方按线索处理，不当作结论。
/// </summary>
public sealed class WorkshopInfo
{
    public string? Title { get; set; }
    public string? OwnerSteamId { get; set; }
    public int? Subscriptions { get; set; }
    public int? Favorited { get; set; }
    public int? VotesUp { get; set; }
    public int? VotesDown { get; set; }
    public double? Score { get; set; }
    public int? Views { get; set; }
    public long? TimeCreated { get; set; }
    public long? TimeUpdated { get; set; }
    public string? ProfileLevel { get; set; }
    public string? ProfileVisibility { get; set; }
    public int? ChangelogEntryCount { get; set; }
    public int? ChangelogDateCount { get; set; }
    public bool? CommentsOpen { get; set; }
    public List<WorkshopWarning> PublicWarnings { get; set; } = new();
    public DateTimeOffset? FetchedAt { get; set; }
    public string? UnavailableReason { get; set; }
}

/// <summary>
/// 工坊元数据数据源抽象。现阶段只有接口与 Noop 兜底，不发任何网络请求；
/// 真实抓取实现（API 主源 + 页面兜底）留空待接。
/// </summary>
public interface IWorkshopSource
{
    /// <summary>按工坊 publishedFileId 取一份元数据；抓取或解析失败时填 UnavailableReason。</summary>
    Task<WorkshopInfo?> GetAsync(string publishedFileId, CancellationToken ct);
}

/// <summary>
/// 默认兜底实现：不联网，返回空信息并标 noop_source。
/// 联网关闭或不可达时用它，保证离线扫描路径不受影响。
/// </summary>
public sealed class NoopWorkshopSource : IWorkshopSource
{
    public Task<WorkshopInfo?> GetAsync(string publishedFileId, CancellationToken ct) =>
        Task.FromResult<WorkshopInfo?>(new WorkshopInfo
        {
            UnavailableReason = "noop_source",
            FetchedAt = DateTimeOffset.UtcNow
        });
}

/// <summary>
/// 按条目本地缓存装饰器：把真实源的结果写进 &lt;root&gt;\_State\workshop\&lt;id&gt;.json，
/// TTL 24 小时；过期时先回旧值（stale-while-revalidate），下次调用再刷新。
/// 只存本机，不上传任何内容；抓取失败的临时结果不写缓存。
/// </summary>
public sealed class CachedWorkshopSource : IWorkshopSource
{
    private const int CacheTtlHours = 24;
    private readonly IWorkshopSource _inner;

    public CachedWorkshopSource(IWorkshopSource inner) => _inner = inner;

    public async Task<WorkshopInfo?> GetAsync(string publishedFileId, CancellationToken ct)
    {
        // 缓存只是加速层：缓存目录不可用或台账读失败时，跳过缓存直扫内层，本次结果也不落缓存。
        string? path = null;
        (DateTimeOffset cachedAt, WorkshopInfo? info)? cached = null;
        try
        {
            path = CachePath(publishedFileId);
            cached = ReadCache(path);

            if (cached is { } c && c.info is { } fresh && IsFresh(c.cachedAt))
                return fresh;
        }
        catch
        {
            path = null;
            cached = null;
        }

        var fetched = await _inner.GetAsync(publishedFileId, ct).ConfigureAwait(false);

        if (fetched is { UnavailableReason: null })
        {
            if (path is not null) WriteCache(path, fetched);
            return fetched;
        }

        // 刷新失败：有旧值就回旧值（标 stale），没有就透传空结果。
        if (cached is { } sc && sc.info is { } stale)
        {
            stale.UnavailableReason = "stale_revalidate_failed";
            return stale;
        }
        return fetched;
    }

    private static bool IsFresh(DateTimeOffset cachedAt) =>
        DateTimeOffset.UtcNow - cachedAt <= TimeSpan.FromHours(CacheTtlHours);

    private static string CachePath(string publishedFileId)
    {
        var root = SafeRoot();
        var dir = Path.Combine(root, "_State", "workshop");
        Directory.CreateDirectory(dir);
        var id = string.Concat((publishedFileId ?? "").Where(char.IsAsciiDigit));
        if (id.Length == 0) id = "unknown";
        return Path.Combine(dir, $"{id}.json");
    }

    private static string SafeRoot()
    {
        try { return RimWorldPaths.Root; }
        catch { return Path.Combine(Path.GetTempPath(), "rimworld-workshop-cache"); }
    }

    private static (DateTimeOffset cachedAt, WorkshopInfo? info)? ReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("cachedAt", out var at)) return null;
            var cachedAt = at.GetDateTimeOffset();
            WorkshopInfo? info = null;
            if (doc.RootElement.TryGetProperty("info", out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Object)
                info = System.Text.Json.JsonSerializer.Deserialize<WorkshopInfo>(el.GetRawText());
            return (cachedAt, info);
        }
        catch { return null; }
    }

    private static void WriteCache(string path, WorkshopInfo info)
    {
        try
        {
            var entry = new { cachedAt = DateTimeOffset.UtcNow, info };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(entry));
        }
        catch { /* 缓存写失败不影响主流程 */ }
    }
}
