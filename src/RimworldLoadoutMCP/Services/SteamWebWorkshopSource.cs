using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 真实工坊数据源：先接 ISteamRemoteStorage/GetPublishedFileDetails/v1 的公开字段。
/// 只做匿名公开读取，不携带 Cookie / 登录态。作者等级、资料隐私、逐条更新日志
/// 不在这个接口里，对应字段留空；评论开关由页面兜底尽力补，页面改版时静默降级。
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
            info.VotesUp = Int(item["votes_up"]);
            info.VotesDown = Int(item["votes_down"]);
            info.Score = Dbl(item["score"]);
            info.Views = Int(item["views"]);
            info.TimeCreated = Long(item["time_created"]);
            info.TimeUpdated = Long(item["time_updated"]);

            // 页面兜底：只补 API 没给的评论开关；作者等级/隐私、更新日志日期数在静态
            // HTML 里拿不到，留空，不凭页面线索编造。页面改版时这一层静默降级。
            await TryFillCommentsFromPage(info, publishedFileId, ct).ConfigureAwait(false);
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
