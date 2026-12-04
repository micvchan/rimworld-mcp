using RimworldLogServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace RimworldLogServer;

public static class Program
{
    internal const string ServerInstructions = """
        RimworldLogServer 把 RimWorld 日志变成结构化结果，专门解决「600+ 模组、日志几万行、同一报错刷上千次」的排障场景。六项工具：

        1. list_logs：列出某版本可用日志（Player.log / RimDoctor 会话日志 / Unity LocalLow），确认该读哪份。
        2. log_summary：按异常签名聚合（异常类型 + 消息 + 栈顶方法归一化），返回次数、首末行号与时间、样例栈，并把每条归因到模组（packageId、是否启用、置信度），另给 byMod 汇总找出刷屏模组。
        3. log_attribute：把任意异常类型 / 命名空间 / 栈帧文本归因到模组，或判定为原版。
        4. log_diff：对比改前 / 改后两份日志，只回新增、消失、次数变化的签名——A/B 验证专用。
        5. log_watch：按字节偏移增量读取正在运行的日志，反复调用不会重复。
        6. report_bundle：把一次日志分析合成可直接粘贴的 Markdown 报告——整体统计、高频问题表（带指向模组与置信度）、可疑模组表、建议动作。贴吧/工坊/issue 求人看时直接整段贴，不用自己抄。只读日志，不写文件。

        典型工作流：
        - 日常体检：log_summary(version) → 看 byMod 找刷屏者 → 对可疑条目用 log_attribute 核实归属。
        - 要发帖求人看：report_bundle(version, minLevel="error") 直接出 Markdown，粘过去即可。
        - 改动验证：改配置/停模组前留一份日志 → 复跑 → log_diff(改动前, 改动后)，只看 added / removed。
        - 运行中盯盘：log_watch 轮询，新出现的 error 会带计数返回。

        约定与注意：
        - version 默认 1.7，日志默认取 <root>\<version>-SaveData 下最新的一份；root 默认 E:\RimWorld。
        - 归因靠「模组程序集的命名空间前缀 → packageId」索引（缓存于 _State\logmcp\modindex_<version>.json，DLL 未变则复用）。改过 DLL 或新增模组后索引会自动增量更新。
        - confidence=high 表示命名空间/程序集精确命中；medium 为父级命名空间命中；low 为弱推断，需人工复核。
        - packageId 以 local: 开头的是本地自建模组。
        - mod 为「（原版/引擎自身）」表示报错符号全部落在 Verse/RimWorld/UnityEngine/System 命名空间。
        - 归一化会把数字、GUID、路径替换成占位符，因此「同一 bug 不同 tick / 不同坐标」会合并成一条；如果两条签名看起来一样却分开，通常是栈顶方法不同。
        """;

    public static async Task Main(string[] args)
    {
        // --http <port>：起 Streamable HTTP（只绑 127.0.0.1）给只认 URL 的客户端；否则照旧走 stdio
        if (RimworldMcp.Hosting.HttpHost.TryGetPort(args, 8813, out var httpPort, out var stdioArgs))
        {
            try { Console.Error.WriteLine($"[rimworld-log] 工作根目录: {RimWorldPaths.Root}"); }
            catch (Exception ex) { Console.Error.WriteLine($"[rimworld-log] 路径未就绪: {ex.Message}"); }

            await RimworldMcp.Hosting.HttpHost.RunAsync(
                httpPort,
                name: "RimworldLogServer",
                version: "1.0.0",
                title: "RimWorld Log Server",
                instructions: ServerInstructions,
                configureTools: mcp => mcp.WithTools(McpInterop.VisibleTools(typeof(LogTools).Assembly)));
            return;
        }

        var builder = Host.CreateApplicationBuilder(stdioArgs);

        // stdio 传输下 stdout 只能有 JSON-RPC：Console 提供程序会把「低于阈值」的日志写到 stdout，
        // 所以阈值必须给到 Trace（全都进 stderr），否则 info 级的传输日志会把协议流冲坏（SDK 2.4 实测）。
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "RimworldLogServer",
                    Version = "1.0.0",
                    Title = "RimWorld Log Server"
                };
                options.ServerInstructions = ServerInstructions;
            })
            .WithStdioServerTransport()
            .WithTools(McpInterop.VisibleTools(typeof(LogTools).Assembly));

        try { Console.Error.WriteLine($"[rimworld-log] 工作根目录: {RimWorldPaths.Root}"); }
        catch (Exception ex) { Console.Error.WriteLine($"[rimworld-log] 路径未就绪: {ex.Message}"); }

        await builder.Build().RunAsync();
    }
}



