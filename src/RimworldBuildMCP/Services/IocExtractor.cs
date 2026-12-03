using System.Text.RegularExpressions;

namespace RimworldBuildServer.Services;

/// <summary>
/// 离线从程序集/脚本文本里捞外联痕迹：URL、IPv4、Telegram / Discord webhook 等。
///
/// 这一步只做字符串提取，不联网、不查信誉、不判断域名好坏。命中只是“这里写过一个
/// 外联地址”，正常模组的更新检查、文档链接、讨论服链接也会被列出来；良性域名单独
/// 标 `benign` 压噪音，但标了良性也不代表安全。可疑地址仍要人工看 + 本机 AV 复核。
/// </summary>
public sealed class IocEntry
{
    public string Kind { get; init; } = "";      // url | ipv4 | telegram | discord-webhook | slack-webhook | webhook
    public string Value { get; init; } = "";
    public string? Host { get; init; }
    public bool Benign { get; init; }
}

public static class IocExtractor
{
    // 只抓 URL 合法 ASCII 字符；中文/全角/控制字符天然在边界外，避免把二进制里相邻的
    // UI 文案、证书文本黏进地址尾巴。
    private static readonly Regex UrlRx = new(
        @"https?://[A-Za-z0-9._~:/?#\[\]@!$&'()*+,;=%-]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IpRx = new(
        @"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HostRx = new(
        @"^[A-Za-z0-9.-]+\.[A-Za-z]{2,}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 常见良性域名后缀：只是把文档/商店/开源仓库/证书链链接压到列表后面，不是安全背书。
    private static readonly string[] BenignHostSuffixes =
    {
        "steamcommunity.com", "steampowered.com", "steamcdn-a.akamaihd.net", "github.com",
        "githubusercontent.com", "unity3d.com", "unity.com", "ludeon.com", "rimworldgame.com",
        "rimworldwiki.com", "wikipedia.org", "google.com", "microsoft.com", "nuget.org",
        "jetbrains.com", "discord.gg", "x.com", "twitter.com", "reddit.com", "steamdb.info",
        "digicert.com", "entrust.com", "sectigo.com", "verisign.com", "globalsign.com",
        "w3.org", "azureedge.net", "skype.com", "aka.ms"
    };

    public static List<IocEntry> Extract(IEnumerable<string?> texts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<IocEntry>();

        foreach (var raw in texts)
        {
            if (string.IsNullOrEmpty(raw)) continue;

            foreach (Match m in UrlRx.Matches(raw))
                AddUrl(entries, seen, Clean(m.Value));

            foreach (Match m in IpRx.Matches(raw))
                AddIp(entries, seen, m.Value, raw, m.Index);
        }

        // 可疑类在前，良性在后；同类按值排序，输出稳定
        return entries
            .OrderBy(e => e.Benign ? 1 : 0)
            .ThenBy(e => e.Kind, StringComparer.Ordinal)
            .ThenBy(e => e.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void AddUrl(List<IocEntry> entries, HashSet<string> seen, string url)
    {
        if (url.Length < 8 || !seen.Add("url:" + url)) return;

        string? host = null;
        try { if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) host = uri.Host; } catch { }

        // 没有合法域名（缺点、缺字母 TLD，如二进制里切出来的 "https://gist"）不算外联地址。
        if (host == null || !HostRx.IsMatch(host)) return;

        var kind = ClassifyUrl(url);
        var benign = IsBenignHost(host);

        entries.Add(new IocEntry { Kind = kind, Value = url, Host = host, Benign = benign });
    }

    private static void AddIp(List<IocEntry> entries, HashSet<string> seen, string ip, string raw, int index)
    {
        if (!seen.Add("ip:" + ip)) return;

        var parts = ip.Split('.');
        // 前导零段不是合法 IPv4（如 01.6.1.3），多半是版本号误切，直接丢弃。
        if (parts.Any(p => p.Length > 1 && p[0] == '0')) return;

        var benign = IsPrivateOrLoopback(parts) || LooksLikeVersion(raw, index, ip.Length);
        entries.Add(new IocEntry { Kind = "ipv4", Value = ip, Benign = benign });
    }

    /// <summary>按点分隔后缀匹配：`github.com` 只放过它本身和 `*.github.com`，
    /// 不放过 `evilgithub.com` 这类把良性词拼进前缀的仿冒域名。</summary>
    private static bool IsBenignHost(string host) =>
        BenignHostSuffixes.Any(s => host.Equals(s, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));

    /// <summary>IP 紧邻 Version/程序集版本元数据时，多半是程序集版本号而不是外联地址，标良性压后。
    /// UTF-16LE 解码后的英文字符夹空字节，先去掉 `\0` 再匹配字样。</summary>
    private static bool LooksLikeVersion(string raw, int index, int len)
    {
        var start = Math.Max(0, index - 24);
        var end = Math.Min(raw.Length, index + len + 24);
        var window = new string(raw[start..end].Where(c => c != '\0').ToArray()).ToLowerInvariant();
        return window.Contains("version")
            || window.Contains("assemblyversion")
            || window.Contains("fileversion");
    }

    private static bool IsPrivateOrLoopback(string[] p)
    {
        if (p.Length != 4) return false;
        if (!int.TryParse(p[0], out var a) || !int.TryParse(p[1], out var b)) return false;
        if (p[0] == "0") return true;                                   // 0.0.0.0
        if (a == 127) return true;                                      // 回环
        if (a == 10) return true;                                       // 10.0.0.0/8
        if (a == 192 && b == 168) return true;                          // 192.168.0.0/16
        if (a == 172 && b is >= 16 and <= 31) return true;               // 172.16.0.0/12
        return false;
    }

    private static string ClassifyUrl(string url)
    {
        var u = url.ToLowerInvariant();
        if (u.Contains("api.telegram.org/bot") || u.Contains("t.me/") || u.Contains("telegram.org"))
            return "telegram";
        if (u.Contains("discord.com/api/webhooks") || u.Contains("discordapp.com/api/webhooks"))
            return "discord-webhook";
        if (u.Contains("hooks.slack.com")) return "slack-webhook";
        if (u.Contains("webhook.site") || u.Contains("hooks.")) return "webhook";
        return "url";
    }

    private static string Clean(string url)
    {
        var trim = url.TrimEnd('.', ',', ';', ':', '"', '\'', ')', ']', '>', '}');
        return trim;
    }
}
