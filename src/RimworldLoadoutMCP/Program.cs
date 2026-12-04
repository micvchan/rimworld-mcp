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
        6. save_baseline：更新已知可玩基线，并同时刷新内容指纹台账。必须同时传 confirm=true 与 saveVerified=true（项目规矩：存档确认能载入才更新基线），否则直接拒绝。
        7. check_shadow：查 packageId 顶替。列所有共用同一 packageId 的副本——包含没启用的那份，因为游戏按 packageId 找模组、按目录顺序取第一个，未启用的副本也可能顶掉你要的那份。分组同时覆盖版本 Mods 目录与工坊 content 目录，跨目录撞车也摊开。旁证：工坊 publishedFileId 与目录号是否一致（转载改包的痕迹）、工坊副本与本地副本是否并存、packageId 形状是否异常。
        8. check_fingerprint：拿当前 DLL 和验证过的状态比。报 changed（同目录内容变了）/ shadow（同 id 冒出第二份）/ repackaged（目录被整包换名）/ gone。常态只做文件枚举，便宜的签名变了才算哈希。
        9. workshop_info：按工坊 publishedFileId 取公开元数据（订阅、好评比、浏览量、创建/更新时间等）。默认离线返回 noop_source；设 RIMWORLD_WORKSHOP_ONLINE=1 才联网。联网数据只是线索，不能单独定高危。
        10. av_check：对单个文件调用本机已装的杀软（Kaspersky avp.com）做只读扫描，/i0 只报告不解毒不删除。默认 noop_source；设 RIMWORLD_AV_CHECK=1 才调用。引擎检出只是弱线索，不能单独定高危。
        11. av_scan_all：批量遍历所选模组（默认本地 Mods + 工坊全部）的代码与可执行文件（DLL/.rimunity/exe/scr/com/pif/msi/cpl），走 av_check 同一套按哈希缓存的判定，串行调用。默认 noop_source；引擎命中只是弱线索，不能单独定高危。
        12. interop_status：看与其他 RimWorld MCP 的能力分工（十项能力各归谁、哪些工具已让位）。
        13. set_interop：登记/撤销「哪个工具让位给哪个 MCP」，写 _State\\mcp-interop.json，必须 confirm=true。
        14. full_check：一键体检。把排序（check_load_order）、顶替（check_shadow）、指纹（check_fingerprint）、最新存档（check_save）四件事合成一次调用，返回 level（blocking / review / clean）、分段摘要和按优先级排好的下一步。排查第一句话就用它，省得逐个工具问。要走遍存档或 DLL 的深层，deep 给档位：defs（save_defs 的 Def 对账，约 10 秒）、patches（patch_overlap 的补丁重叠，约 3 秒）、both（两项，十几秒），默认 off。
        15. check_assets：贴图引用核对。索引原版资产（Assets.zip，含各 DLC）与启用模组的 Textures 目录，扫所有 Defs 里的 texPath / texturePath，报缺文件、大小写不符、0 字节、多个模组提供同一张图，并按模组汇总缺失条数。缺图在游戏里就是粉图/白图。
        16. emit_client_config：生成 MCP 客户端配置片段（mcpServers JSON，含 RIMWORLD_ROOT），按解压目录推断三个 exe 的位置，并说清各客户端该贴到哪里。只生成文本，不写任何配置文件。
        17. save_defs：存档 Def 对账。把 .rws 里每一处 <def> 和当前配置（Core / DLC / 启用模组的 Defs 与 Patches）里的 defName 比，列出存档要用、现在却没定义的项：先回头指到「已安装但没启用」的模组，再去启用模组 DLL 的字节里找这个名字（UTF-16 字面量 / UTF-8 常量都查），模组代码里 new 出来的 def 能说出是哪个模组；蓝图/框架、尸体/肉、资质、图纸、成瘾这类游戏自己生成的 def 单独标出来，不算问题。
        18. patch_overlap：Harmony 重叠。[HarmonyPatch] 特性精确读；代码里手写 harmony.Patch(...) 的，从方法体里的 ldtoken 反推目标并标成 manual（字节级扫描，不是完整 IL 解码）。按方法聚合，列出被 2 个以上模组同时补的方法与补丁类型。第一次扫约 3 秒，之后走缓存。
        19. suspect：把报错栈和补丁重叠对起来，给「最可能是哪几个模组」的候选。日志按修改时间自动找（Player.log、RimArcho 的 ArchoMonitor.log、RimDoctor 收集的），Unity 明文栈与 JSON-lines 都能读；栈帧落在被补过的方法上才算候选，目标精确相同给满权重、只撞到同类型的别的方法降权并标 match=sameType。如果日志是 RimArcho 格式、自带 relatedModIds / roles，会直接输出它自己的归因（attribution：谁被标成补丁方、谁在栈里）与 patch→stack 配对，这比反推可信，两条不一致时以日志归因为准。栈里带 Harmony 标注（"- POSTFIX 模组: 目标 <- 补丁方法"）时优先用它，这是最硬的证据，输出在 annotated；没有标注时给 topErrors（报错原文前几条，TypeLoadException 这类常常自己就点名了程序集）。日志器（Verse.Log / JobUtility / HarmonyLib）的帧不算嫌疑点。只给候选，不判定谁对谁错。
        20. doctor：自检。一次查完第一次用最容易踩的坑：RIMWORLD_ROOT 解析到哪、版本目录与 Data 在不在、Mods 与工坊各认到多少个模组、存档目录与最新存档、日志找不找得到（哪份会被 suspect 读）、_State 缓存能不能写、手上这个 exe 是自包含单文件还是框架依赖。返回 ok / warn / fail 与下一步。出问题第一个跑它，一秒内回答「路径对不对」。

        典型流程：
        - 只想先看整体：full_check(version) → level=blocking 先修 errors，review 看 shadow/指纹/存档差异，clean 就可以直接进游戏。
        - 新增模组后：list_mods 确认被识别、packageId 没重复 → check_load_order 看有没有硬错误 → sort_plan 看会搬什么 → sort_apply(confirm=true) → 启动游戏 → check_save 确认存档可载入 → save_baseline(confirm=true, saveVerified=true)。
        - 排查「进游戏缺 Def」：check_save 先看存档用了哪些没启用的模组，再 check_load_order 看依赖链。
        - 进游戏就炸、日志一大片红：suspect(version) 拿候选模组和配对 → patch_overlap 看那处被谁补过 → 停掉其中一个再启动一次确认。
        - 装来路不明的模组：先别启用 → check_shadow 看有没有撞车/改包痕迹 → 用 rimworld-build 的 scan_mod 静态扫一遍 → 确认干净再启用 → save_baseline 记指纹 → 之后每次更新跑 check_fingerprint 复查。

        约定：
        - version 默认 1.7；root 默认 E:\RimWorld；ModsConfig 在 <root>\<version>-SaveData\Config\ModsConfig.xml。
        - 内置 1.6 / 1.7 双版本，各自独立存档目录，互不影响。
        - 排序脚本默认「基线最小位移」：About.xml 里的依赖/loadAfter 只当警告，不搬动——所以 check_load_order 报错而 sort_plan 的 moveCount=0 是正常的，不是 bug。要给这些声明排队就传 strict=true，但那会重推整个顺序（实测 626 项里 608 项换位，还断开 3 个依赖环），动手前先看 moves。tiered=true 是更旧的行为，更少用。
        - 版本化声明（modDependenciesByVersion / loadAfterByVersion / loadBeforeByVersion）只认 v<目标版本> 那一段，缺段就当没有；不会拿别的版本的声明套到当前版本上。
        - 自相矛盾的 About.xml：同一份文件既「依赖 X」又「loadBefore X」。如果 X 也声明 loadAfter 本模组，两边其实一致（本模组在前），那句依赖只当「必须启用」，记 info dependency_order_ignored；如果对方没表态，按依赖排（X 先），并记 info declaration_conflict。两种情况都不算 error/warning。
        - 已知例外：<root>\_State\loadorder-exceptions.json（[{"packageId":"…","code":"…","reason":"…"}]）。故意前置/故意后置、或者改动成本大于违规本身的，登记在这里带理由降成 info，在 waived 里返回，不占 errors/warnings 计数。优先级在前两条规则之后：先用规则解释掉矛盾，剩下的才用例外压。
        - 读操作没有副作用；写操作（sort_apply / save_baseline）一律要确认参数。
        - 这些工具能报告撞车与内容变化，但拦不住模组运行，也证明不了模组干净——它们不做程序集加载，只读 About.xml 与文件哈希。
        - 互操作：<root>\_State 里登记的 shadow 会让对应工具**从 tools/list 消失**（不是调用报错）。机器上一旦装了在某个能力上更齐全的邻居（RimArcho 的排序、RimSage/Subcore 的 Def 查询、RimDocPlus 的静态分析……），就把重复的那几个登记让位，别让 agent 在两套口径里挑。回答「这个活该用谁」先看 interop_status。

        RimArcho 共存（机器上装了 archo 时）：
        - 两边共用 <root>\<version>-SaveData\Config\ModsConfig.xml。archo 编辑自己的 workspace 副本，只在 archo save / 从它启动器关游戏时落盘，并在同目录留 ModsConfig.xml.rimarcho.bak。
        - sort_apply 发现这份配置由它管理（存在那个 .bak）时默认不写，返回 error=managed_by_rimarcho 并给出两条出路；确实要在这里写就传 overrideRimArcho=true，写完后让用户在 RimArcho 里重新载入（TUI 按 L），否则它下次 save 会拿旧副本覆盖回去。成功覆盖写入会返回 rimArchoWorkspaceStale=true 提示同一件事。
        - 分工：Def 合并 / Patch 模拟 / Harmony / 从 Player.log 归因 / 反编译读源码 归 archo；packageId 顶替（含未启用副本）/ 内容指纹 / 存档兼容 / 启动与冒烟 归这里。check_load_order 的 authority 字段就写这条分工。两边的「问题数」不是同一把尺子，不要互相换算或当成矛盾。
        - 引用语法只有单向可移植：archo 的 pkg:<packageId> 去掉前缀就是这里的 packageId；#<4 字母>、p:<6 位>、log:E3 是 archo 内部 id，这里解析不了，需要时让 archo 自己展开。
        """;

    public static async Task Main(string[] args)
    {
        // --http <port>：起 Streamable HTTP（只绑 127.0.0.1）给只认 URL 的客户端；否则照旧走 stdio
        if (RimworldMcp.Hosting.HttpHost.TryGetPort(args, 8812, out var httpPort, out var stdioArgs))
        {
            try { Console.Error.WriteLine($"[rimworld-loadout] 工作根目录: {RimWorldPaths.Root}"); }
            catch (Exception ex) { Console.Error.WriteLine($"[rimworld-loadout] 路径未就绪: {ex.Message}"); }

            await RimworldMcp.Hosting.HttpHost.RunAsync(
                httpPort,
                name: "RimworldLoadoutServer",
                version: "1.0.0",
                title: "RimWorld Loadout Server",
                instructions: ServerInstructions,
                // 不用 WithToolsFromAssembly：先把 _State\mcp-interop.json 里让位给别人的工具摘掉，
                // 被屏蔽的工具不会出现在 tools/list 里，agent 不会看到两套口径。
                configureTools: mcp => mcp.WithTools(McpInterop.VisibleTools(typeof(LoadoutTools).Assembly)));
            return;
        }

        var builder = Host.CreateApplicationBuilder(stdioArgs);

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
            // 不用 WithToolsFromAssembly：先把 _State\mcp-interop.json 里让位给别人的工具摘掉，
            // 被屏蔽的工具不会出现在 tools/list 里，agent 不会看到两套口径。
            .WithTools(McpInterop.VisibleTools(typeof(LoadoutTools).Assembly));

        try { Console.Error.WriteLine($"[rimworld-loadout] 工作根目录: {RimWorldPaths.Root}"); }
        catch (Exception ex) { Console.Error.WriteLine($"[rimworld-loadout] 路径未就绪: {ex.Message}"); }

        await builder.Build().RunAsync();
    }
}




