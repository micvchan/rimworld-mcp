using RimworldBuildServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RimworldBuildServer.Tools;
using RimworldMcp.Hosting;

// 两种传输共用一个 exe：
//   不传参数      → stdio，MCP 客户端自己拉进程（原有用法，不变）
//   --http 8811   → Streamable HTTP，只绑 127.0.0.1，给只认 URL 的客户端（豆包自定义连接器）
if (HttpHost.TryGetPort(args, 8811, out var httpPort, out var stdioArgs))
{
    try { Console.Error.WriteLine($"[rimworld-build] 工作根目录: {RimWorldPaths.Root}"); }
    catch (Exception ex) { Console.Error.WriteLine($"[rimworld-build] 路径未就绪: {ex.Message}"); }

    await HttpHost.RunAsync(
        httpPort,
        name: "rimworld-build",
        version: "1.0.0",
        title: "RimWorld Build Server",
        instructions: null,
        configureTools: mcp => mcp.WithTools(McpInterop.VisibleTools(typeof(BuildTools).Assembly)));
    return;
}

var builder = Host.CreateApplicationBuilder(stdioArgs);
// stdio 传输下 stdout 只能有 JSON-RPC：Console 提供程序会把「低于阈值」的日志写到 stdout，
// 所以阈值必须给到 Trace（全都进 stderr），否则 info 级的传输日志会把协议流冲坏（SDK 2.4 实测）。
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "rimworld-build", Version = "1.0.0" };
    })
    .WithStdioServerTransport()
    .WithTools(McpInterop.VisibleTools(typeof(BuildTools).Assembly));


// 启动时把解析结果打到 stderr，配置错了在 MCP 客户端日志里一眼能看到
try
{
    Console.Error.WriteLine($"[rimworld-build] 工作根目录: {RimWorldPaths.Root}");
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[rimworld-build] 路径未就绪: {ex.Message}");
}

await builder.Build().RunAsync();
