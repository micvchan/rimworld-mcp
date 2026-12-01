using RimworldLoadoutServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace RimworldLoadoutServer;

public static class Program
{
    internal const string ServerInstructions = """
        RimworldLoadoutServer 管 RimWorld 的「模组清单 / 排序 / 存档兼容」三件事，底层复用项目里已有的 RimDoctorAutoSort.ps1，不另写一套排序算法。

        工具：
        1. list_mods：模组清单与元数据（packageId、启用状态与位置、supportedVersions、依赖、loadAfter/loadBefore、LoadFolders 分段、重复包名、是否工坊目录）。
        2. check_load_order：排序体检——重复 packageId、缺依赖、依赖未启用、依赖排在依赖方之后、版本不符、loadAfter/loadBefore 违规、声明不兼容却同时启用、有模组排在 Core 之前。
        3. check_save：读存档 .rws 的 meta.modIds，和当前 ModsConfig 求差集，判断能不能载入。
        4. sort_plan：把 ModsConfig 复制到临时目录，在副本上试跑排序脚本，返回会搬动的模组与警告。不碰真实配置。
        5. sort_apply：真正写 ModsConfig（脚本自带备份 + 读回校验 + 游戏运行中拒写）。必须传 confirm=true。
        6. save_baseline：更新已知可玩基线。必须同时传 confirm=true 与 saveVerified=true（项目规矩：存档确认能载入才更新基线），否则直接拒绝。

        典型流程：
        - 新增模组后：list_mods 确认被识别、packageId 没重复 → check_load_order 看有没有硬错误 → sort_plan 看会搬什么 → sort_apply(confirm=true) → 启动游戏 → check_save 确认存档可载入 → save_baseline(confirm=true, saveVerified=true)。
        - 排查「进游戏缺 Def」：check_save 先看存档用了哪些没启用的模组，再 check_load_order 看依赖链。

        约定：
        - version 默认 1.7；root 默认 E:\RimWorld；ModsConfig 在 <root>\<version>-SaveData\Config\ModsConfig.xml。
        - 内置 1.6 / 1.7 双版本，各自独立存档目录，互不影响。
        - 排序脚本默认「基线最小位移」；tiered=true 才会大搬家，请谨慎。
        - 读操作没有副作用；写操作（sort_apply / save_baseline）一律要确认参数。
        """;

    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        // stdio 传输下 stdout 只能有 JSON-RPC：Console 提供程序会把「低于阈值」的日志写到 stdout，
        // 所以阈值必须给到 Trace（全都进 stderr），否则 info 级的传输日志会把协议流冲坏（SDK 2.4 实测）。
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "RimworldLoadoutServer",
                    Version = "1.0.0",
                    Title = "RimWorld Loadout Server"
                };
                options.ServerInstructions = ServerInstructions;
            })
            .WithStdioServerTransport()
            .WithToolsFromAssembly();

        try { Console.Error.WriteLine($"[rimworld-loadout] 工作根目录: {RimWorldPaths.Root}"); }
        catch (Exception ex) { Console.Error.WriteLine($"[rimworld-loadout] 路径未就绪: {ex.Message}"); }

        await builder.Build().RunAsync();
    }
}


