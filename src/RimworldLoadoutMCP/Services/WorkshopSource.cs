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
/// 联网关闭、不可达或尚未接真实抓取时用它，保证离线扫描路径不受影响。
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
