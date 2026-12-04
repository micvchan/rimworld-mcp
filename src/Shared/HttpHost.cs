using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace RimworldMcp.Hosting;

/// <summary>
/// 同一份 exe 支持两种传输：
/// <list type="bullet">
/// <item>默认 stdio —— MCP 客户端自己拉进程，走标准输入输出；</item>
/// <item><c>--http 8811</c> —— 起一个只绑 127.0.0.1 的 HTTP 端点（Streamable HTTP，路径 /mcp），
/// 给只认 URL 的客户端用，例如豆包的「自定義聯接器」。</item>
/// </list>
/// HTTP 模式不对外网开放，也不做鉴权：它服务的是本机上另一个进程，暴露到 0.0.0.0 等于把
/// 编译、装 DLL、改 ModsConfig 这些工具交给同网段的任何人。
/// </summary>
public static class HttpHost
{
    /// <summary>
    /// 从命令行里摘出 <c>--http [port]</c> / <c>--http=port</c>。没有这个开关就返回 false，调用方继续走 stdio。
    /// </summary>
    public static bool TryGetPort(string[] args, int defaultPort, out int port, out string[] rest)
    {
        port = 0;
        var kept = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a is "--http" or "-http")
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p > 0 && p < 65536)
                {
                    port = p;
                    i++;
                }
                else port = defaultPort;
                continue;
            }
            if (a.StartsWith("--http=", StringComparison.Ordinal))
            {
                var v = a["--http=".Length..];
                port = int.TryParse(v, out var p2) && p2 > 0 && p2 < 65536 ? p2 : defaultPort;
                continue;
            }
            kept.Add(a);
        }
        rest = kept.ToArray();
        return port > 0;
    }

    public static async Task RunAsync(
        int port,
        string name,
        string version,
        string? title,
        string? instructions,
        Action<IMcpServerBuilder> configureTools)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            // 用入口程序集名，不是服务名：ASP.NET 会按 ApplicationName 去加载同名「hosting startup」程序集，
            // 传服务名（如 rimarcho）就会在日志里刷一条 crit "Startup assembly ... failed to execute"
            ApplicationName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? name
        });
        builder.WebHost.UseSetting(WebHostDefaults.PreventHostingStartupKey, "true");

        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");

        var mcp = builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = name,
                    Version = version,
                    Title = title ?? name
                };
                options.ServerInstructions = instructions;
            })
            .WithHttpTransport();
        configureTools(mcp);

        var app = builder.Build();
        // 探活端点：客户端填完 URL 想先确认「这个端口上跑的是谁」，不必发一次完整的 MCP 握手
        app.MapGet("/health", () => Results.Text($"ok {name} {version}", "text/plain"));
        app.MapMcp("/mcp");

        Console.Error.WriteLine($"[{name}] HTTP 模式：http://127.0.0.1:{port}/mcp（只绑本机回环）");
        await app.RunAsync();
    }
}
