using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace RimworldStdioBridge;

/// <summary>
/// 一个下游工具的本地影子：<see cref="Tool"/> 原样用下游那份（名字、描述、inputSchema 都不改写），
/// 调用时把 arguments 原封不动转下去，返回的 content / isError 也原样带回。
/// 这样桥接层不会编出一个和下游不一致的 schema——agent 看到的入参说明就是 RimArcho 自己写的。
/// </summary>
internal sealed class ProxyTool : McpServerTool
{
    private readonly McpClient _client;
    private readonly Tool _tool;

    public ProxyTool(McpClient client, McpClientTool tool)
    {
        _client = client;
        _tool = tool.ProtocolTool;
    }

    public override Tool ProtocolTool => _tool;

    // 下游工具不是从 MethodInfo 反射出来的，没有特性可报
    public override IReadOnlyList<object> Metadata => [];

    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> context,
        CancellationToken cancellationToken = default)
    {
        var arguments = context.Params?.Arguments is { } raw
            ? raw.ToDictionary(kv => kv.Key, kv => (object?)kv.Value)
            : null;

        try
        {
            return await _client.CallToolAsync(_tool.Name, arguments, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            // 下游抛错也当工具结果返回，别让 HTTP 请求 500：客户端要读到的是
            // 「这个工具失败了，原因是…」，而不是传输层断了
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"下游工具 {_tool.Name} 调用失败: {ex.Message}" }]
            };
        }
    }
}
