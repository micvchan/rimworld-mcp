using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;

namespace RimworldLoadoutServer;

/// <summary>
/// 与其他 RimWorld MCP / 工具的互操作：当机器上已经装了一个在这些能力上更齐全的 MCP 时，
/// 把本服务里重复的那些工具**从 tools/list 里摘掉**（不是运行时报错，是根本不列出来），
/// 免得 agent 在同一件事上看到两套口径。
///
/// 配置：&lt;root&gt;\_State\mcp-interop.json
/// { "shadows": [ { "tool": "sort_plan", "by": "ToumanLin/RimArcho", "reason": "…" } ] }
///
/// 只影响工具可见性，不改任何行为；删掉记录（或调 set_interop）就恢复。
/// </summary>
public static class McpInterop
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed class ShadowEntry
    {
        public string Tool { get; set; } = "";
        public string By { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    public static string Root =>
        Environment.GetEnvironmentVariable("RIMWORLD_ROOT") is { Length: > 0 } r ? r : @"E:\RimWorld";

    public static string ConfigPath => Path.Combine(Root, "_State", "mcp-interop.json");

    private static List<ShadowEntry>? _cache;
    private static DateTime _cacheStamp;

    /// <summary>读配置；文件时间戳变了就重读（改完不用重启服务）。</summary>
    public static List<ShadowEntry> Shadows()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return _cache = new List<ShadowEntry>();
            var stamp = File.GetLastWriteTimeUtc(ConfigPath);
            if (_cache != null && stamp == _cacheStamp) return _cache;
            var node = JsonNode.Parse(File.ReadAllText(ConfigPath));
            var list = new List<ShadowEntry>();
            if (node?["shadows"] is JsonArray arr)
                foreach (var item in arr)
                {
                    if (item is null) continue;
                    list.Add(new ShadowEntry
                    {
                        Tool = (string?)item["tool"] ?? "",
                        By = (string?)item["by"] ?? "",
                        Reason = (string?)item["reason"] ?? ""
                    });
                }
            _cacheStamp = stamp;
            return _cache = list;
        }
        catch
        {
            return _cache ??= new List<ShadowEntry>();
        }
    }

    public static ShadowEntry? Find(string tool) =>
        Shadows().FirstOrDefault(s => string.Equals(s.Tool, tool, StringComparison.OrdinalIgnoreCase));

    public static bool IsShadowed(string tool) => Find(tool) != null;

    /// <summary>把带 [McpServerToolType] 的类里没被屏蔽的工具注册出去。</summary>
    public static IEnumerable<McpServerTool> VisibleTools(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            if (type.GetCustomAttribute<McpServerToolTypeAttribute>() is null) continue;
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attr is null) continue;
                var name = string.IsNullOrWhiteSpace(attr.Name) ? method.Name : attr.Name!;
                var shadow = Find(name);
                if (shadow != null)
                {
                    Console.Error.WriteLine($"[interop] 屏蔽 {name}（{shadow.By} 更齐全：{shadow.Reason}）");
                    continue;
                }
                yield return McpServerTool.Create(method);
            }
        }
    }

    public static void Write(IEnumerable<ShadowEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var obj = new JsonObject
        {
            ["shadows"] = new JsonArray(entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Tool))
                .Select(e => (JsonNode)new JsonObject
                {
                    ["tool"] = e.Tool,
                    ["by"] = e.By,
                    ["reason"] = e.Reason
                }).ToArray())
        };
        File.WriteAllText(ConfigPath, obj.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        _cache = null;
    }

    /// <summary>能力 → 本服务的工具 → 更齐全的邻居。用来回答「哪个 MCP 该管哪件事」。</summary>
    public static object CapabilityMatrix()
    {
        var rows = new (string Capability, string[] Ours, string[] Peers)[]
        {
            ("加载顺序：试算/落盘",
                new[] { "sort_plan", "sort_apply" },
                new[] { "ToumanLin/RimArcho（sort + save，且它管着同一份 ModsConfig）", "Rimmerge-Project/rimmerge（apply + merge patch）" }),
            ("加载顺序：审计（依赖/声明/版本）",
                new[] { "check_load_order", "list_mods" },
                new[] { "w1ck3ds0d4/RimDocPlus（静态排序分析 + 修复配方）", "Rimmerge-Project/rimmerge（冲突台账）", "RimArcho problems（合并 Def 后更准）" }),
            ("存档兼容",
                new[] { "check_save" },
                new[] { "无同类：它家做「顺序对不对」，不做「这个存档还能不能开」" }),
            ("packageId 顶替 / 内容指纹",
                new[] { "check_shadow", "check_fingerprint", "save_baseline" },
                new[] { "无同类" }),
            ("日志归因（谁报的错）",
                new[] { "log_summary", "log_attribute", "log_diff", "log_watch", "list_logs" },
                new[] { "RimArcho（从 Player.log 归因，含逐行调用栈）", "RimDocPlus（逐模组 stack 归因 + tick 计时）" }),
            ("Def 检索 / 继承展开",
                new[] { "search_defs", "get_def_data", "list_defs_by_type", "get_def_template", "search_mods", "list_mods（data 侧）" },
                new[] { "realloon/RimSage（104★，在线服务 + 自托管）", "dyan-premeq/Subcore（重建 LoadFolders 后索引，模组环境下更准）", "mushroomTW/rimworld-mod-mcp" }),
            ("Patch 求值（PatchOperation）",
                new[] { "get_def_patches" },
                new[] { "Subcore（按加载顺序求值后合并，最接近游戏真实结果）", "RimArcho problems" }),
            ("C# API / 类型查询",
                new[] { "api_check", "type_info" },
                new[] { "RimSage（读游戏源码符号）", "rimworld-mod-mcp（反编译已装模组）", "Azetus/RimSourceHelper（调用图）" }),
            ("模组构建 / 安装",
                new[] { "build_mod", "install_dll", "check_mod", "audit_mods", "diagnose" },
                new[] { "rimworld-mod-mcp（构建 + 隔离测试）", "RimWorldForge（Def 索引 + 静态校验）" }),
            ("开发脚手架（新模组 / Def / Comp / Harmony 补丁 / 开发循环）",
                new[] { "scaffold_mod", "new_def", "new_comp", "new_patch", "dev_cycle" },
                new[] { "无同类：邻居 MCP 都读现成的 Def 与补丁，不生成骨架" }),
            ("XML 补丁生成（PatchOperation）",
                new[] { "new_xml_patch" },
                new[] { "RimArcho get_patches（读现有补丁并按加载顺序模拟求值，只读不生成）", "Subcore（合并求值，最接近游戏真实结果）" }),
            ("贴图占位（生成占位 PNG）",
                new[] { "new_texture" },
                new[] { "RimArcho manage_textures（处理已有贴图）。两者不重叠：本服务只生成占位图让新 Def 能加载，不编辑已有贴图，两边并存。" }),
            ("运行期控制（在游戏里干活）",
                new[] { "game_status", "game_launch", "game_stop", "smoke_test" },
                new[] { "pardeike/RimBridgeServer（48★，游戏内 MCP）", "rakanssh/rimcp（80+ 工具）", "mushroomTW/RimAgent" })
        };

        return rows.Select(r => new
        {
            capability = r.Capability,
            ours = r.Ours.Length == 0 ? null : r.Ours,
            peers = r.Peers,
            shadowed = r.Ours.Where(IsShadowed).Select(t => new { tool = t, by = Find(t)!.By }).ToArray()
        });
    }
}
