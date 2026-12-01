using RimworldBuildServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RimworldBuildServer.Tools;

var builder = Host.CreateApplicationBuilder(args);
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

