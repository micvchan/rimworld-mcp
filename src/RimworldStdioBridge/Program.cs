using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RimworldMcp.Hosting;

namespace RimworldStdioBridge;

/// <summary>
/// 把只提供 stdio 的 MCP 服务（例如 RimArcho 的 <c>archo mcp</c>）转成一个本机 HTTP 端点，
/// 给只肯填 URL 的客户端用。
///
/// 启一个子进程作为 MCP 客户端连上去，handshake 后把对方的 <c>tools/list</c> 原样镜像成本机的工具：
/// 名字、描述、入参 schema 都不改写，调用时把 arguments 原封不动转发，返回的 content / isError 也不改。
/// 所以桥接层不会是「第二套口径」——它看到的工具就是下游服务声明的那些。
///
/// 用法：
///   RimworldStdioBridge.exe --http 8814 --name rimarcho -- C:\Path\archo.exe mcp --tools all
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "--help" or "-h"))
        {
            Console.Error.WriteLine("用法: RimworldStdioBridge.exe --http <端口> [--name <名字>] [--env KEY=VALUE ...] -- <命令> [参数...]");
            return args.Length == 0 ? 2 : 0;
        }

        var port = 0;
        var name = "stdio-bridge";
        var title = "";
        var env = new Dictionary<string, string?>();
        var child = new List<string>();
        var afterSeparator = false;

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (afterSeparator) { child.Add(a); continue; }
            switch (a)
            {
                case "--":
                    afterSeparator = true;
                    break;
                case "--http":
                    if (i + 1 < args.Length && int.TryParse(args[++i], out var p)) port = p;
                    break;
                case "--name":
                    if (i + 1 < args.Length) name = args[++i];
                    break;
                case "--title":
                    if (i + 1 < args.Length) title = args[++i];
                    break;
                case "--env":
                    if (i + 1 < args.Length)
                    {
                        var kv = args[++i];
                        var eq = kv.IndexOf('=');
                        if (eq > 0) env[kv[..eq]] = kv[(eq + 1)..];
                    }
                    break;
                default:
                    child.Add(a);
                    break;
            }
        }

        if (child.Count == 0)
        {
            Console.Error.WriteLine("缺少下游命令：用 -- 分隔，例如 -- archo.exe mcp");
            return 2;
        }
        if (port <= 0)
        {
            Console.Error.WriteLine("桥接层只做 HTTP 输出，请给 --http <端口>");
            return 2;
        }

        Console.Error.WriteLine($"[{name}] 下游: {string.Join(' ', child)}");

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = name,
            Command = child[0],
            Arguments = child.Skip(1).ToList(),
            EnvironmentVariables = env.Count > 0 ? env : null
        });

        McpClient client;
        try
        {
            client = await McpClient.CreateAsync(transport);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[{name}] 连不上下游: {ex.Message}");
            return 1;
        }

        var remote = await client.ListToolsAsync();
        Console.Error.WriteLine($"[{name}] 下游提供 {remote.Count} 个工具，开始镜像");

        var proxyTools = new List<McpServerTool>(remote.Count);
        foreach (var tool in remote)
        {
            proxyTools.Add(new ProxyTool(client, tool));
        }

        await HttpHost.RunAsync(
            port,
            name: name,
            version: "1.0.0",
            title: string.IsNullOrEmpty(title) ? name : title,
            instructions: null,
            configureTools: mcp => mcp.WithTools(proxyTools));

        return 0;
    }
}
