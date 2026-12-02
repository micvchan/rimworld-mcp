using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 真实工坊数据源：先接 ISteamRemoteStorage/GetPublishedFileDetails/v1 的公开字段，
/// 再用静态 HTML 补评论开关、更新日志条目/日期数、作者等级。只做匿名公开读取，
/// 不携带 Cookie / 登录态；页面改版时对应字段静默留空，不凭线索编造。
/// </summary>
public sealed class SteamWebWorkshopSource : IWorkshopSource
{
    private static readonly HttpClient Http = CreateClient();
    private const string DetailsUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("rimworld-mcp/0.1 (workshop metadata; read-only)");
        return client;
    }

    public async Task<WorkshopInfo?> GetAsync(string publishedFileId, CancellationToken ct)
    {
        var info = new WorkshopInfo { FetchedAt = DateTimeOffset.UtcNow };

        if (string.IsNullOrWhiteSpace(publishedFileId))
        {
            info.UnavailableReason = "missing_published_file_id";
            return info;
        }

        try
        {
            var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("itemcount", "1"),
                new KeyValuePair<string, string>("publishedfileids[0]", publishedFileId.Trim())
            });
            using var resp = await Http.PostAsync(DetailsUrl, form, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                info.UnavailableReason = $"http_{(int)resp.StatusCode}";
                return info;
            }

            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonNode? body;
            try { body = JsonNode.Parse(text); }
            catch (JsonException)
            {
                info.UnavailableReason = "bad_json";
                return info;
            }

            var details = body?["response"]?["publishedfiledetails"] as JsonArray;
            var item = details?.FirstOrDefault();
            if (item is null)
            {
                info.UnavailableReason = "item_not_found";
                return info;
            }

            var result = item["result"]?.GetValue<int?>();
            if (result is not null && result != 1)
            {
                info.UnavailableReason = $"item_result_{result}";
                return info;
            }

            info.Title = Str(item["title"]);
            info.OwnerSteamId = Str(item["creator"]) ?? Str(item["author"]);
            info.Subscriptions = Int(item["subscriptions"]);
            info.Favorited = Int(item["favorited"]);
            // votes_up / votes_down / score 这个匿名端点不返回，解析为 null 属正常，
            // 不要在页面线索里反推一个评分出来。
            info.VotesUp = Int(item["votes_up"]);
            info.VotesDown = Int(item["votes_down"]);
            info.Score = Dbl(item["score"]);
            info.Views = Int(item["views"]);
            info.TimeCreated = Long(item["time_created"]);
            info.TimeUpdated = Long(item["time_updated"]);

            // 页面兜底：API 没给的字段由静态 HTML 尽力补；任一层失败都静默降级，
            // 不凭页面线索编造。页面改版时这一层只少取几个字段，不影响 API 主数据。
            await TryFillCommentsFromPage(info, publishedFileId, ct).ConfigureAwait(false);
            await TryFillChangelogFromPage(info, publishedFileId, ct).ConfigureAwait(false);
            await TryFillProfileFromPage(info, ct).ConfigureAwait(false);
            return info;
        }
        catch (OperationCanceledException)
        {
            info.UnavailableReason = "canceled";
            return info;
        }
        catch (Exception e)
        {
            info.UnavailableReason = e.GetType().Name;
            return info;
        }
    }

    private static string? Str(JsonNode? n) => n?.GetValue<string?>();
    private static int? Int(JsonNode? n) => n?.GetValue<int?>();
    private static long? Long(JsonNode? n) => n?.GetValue<long?>();
    private static double? Dbl(JsonNode? n) => n?.GetValue<double?>();

    private async Task TryFillCommentsFromPage(WorkshopInfo info, string id, CancellationToken ct)
    {
        try
        {
            var url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={Uri.EscapeDataString(id)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (html.Contains("commentthread_Comments", StringComparison.OrdinalIgnoreCase))
                info.CommentsOpen = true;
            else if (html.Contains("comments are disabled", StringComparison.OrdinalIgnoreCase))
                info.CommentsOpen = false;
        }
        catch { /* 页面兜底失败不影响 API 已取到的字段 */ }
    }

    private async Task TryFillChangelogFromPage(WorkshopInfo info, string id, CancellationToken ct)
    {
        try
        {
            var url = $"https://steamcommunity.com/sharedfiles/filedetails/changelog/{Uri.EscapeDataString(id)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            // 每个更新一条 headline；条目内 <p id="<unix 时间戳>">。日期数按时间戳对应的
            // UTC 日期去重，避免解析 “28 Oct” 这种缺年份的文本。
            var entries = Regex.Matches(html, "changelog headline");
            info.ChangelogEntryCount = entries.Count;

            var dates = new HashSet<string>();
            foreach (Match m in Regex.Matches(html, "<p id=\"(\\d+)\">"))
            {
                if (long.TryParse(m.Groups[1].Value, out var ts))
                    dates.Add(DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.ToString("yyyy-MM-dd"));
            }
            info.ChangelogDateCount = dates.Count;
        }
        catch { /* 更新日志兜底失败不影响其它字段 */ }
    }

    private async Task TryFillProfileFromPage(WorkshopInfo info, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.OwnerSteamId)) return;
        try
        {
            var url = $"https://steamcommunity.com/profiles/{Uri.EscapeDataString(info.OwnerSteamId)}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            var lvl = Regex.Match(html, "friendPlayerLevelNum\">(\\d+)<");
            if (lvl.Success)
            {
                info.ProfileLevel = lvl.Groups[1].Value;
                // 匿名读不到显式隐私档位：等级/资料可见就记 public，取不到则留空，
                // 不臆断成 private / friends-only。
                info.ProfileVisibility = "public";
            }
        }
        catch { /* 作者资料兜底失败不影响其它字段 */ }
    }
}

/// <summary>
/// 数据源选择：默认走 Noop 离线兜底；只有把环境变量 RIMWORLD_WORKSHOP_ONLINE
/// 设为 1（或 true）才切到真实联网源。离线扫描路径不受影响。
/// </summary>
public static class WorkshopSourceFactory
{
    public static IWorkshopSource Default
    {
        get
        {
            var v = Environment.GetEnvironmentVariable("RIMWORLD_WORKSHOP_ONLINE");
            var online = string.Equals(v, "1", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
            return online ? new CachedWorkshopSource(new SteamWebWorkshopSource()) : new NoopWorkshopSource();
        }
    }
}
