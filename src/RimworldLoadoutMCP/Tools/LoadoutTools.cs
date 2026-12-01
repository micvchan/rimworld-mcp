using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using RimworldLoadoutServer.Services;

namespace RimworldLoadoutServer;

[McpServerToolType]
internal static class LoadoutTools
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static string Root(string? root) =>
        string.IsNullOrWhiteSpace(root) ? RimWorldPaths.Root : root!;

    private static string Json(object o) => JsonSerializer.Serialize(o, JsonOpts);

    private static object ModDto(ModMeta m) => new
    {
        packageId = m.PackageId,
        name = m.Name,
        folder = m.Folder,
        active = m.Active,
        position = m.Active ? m.OrderIndex + 1 : (int?)null,
        supportsTarget = m.SupportsTarget,
        supportedVersions = m.SupportedVersions,
        dependencies = m.Dependencies.Count > 0 ? m.Dependencies : null,
        loadAfter = m.LoadAfter.Count > 0 ? m.LoadAfter : null,
        loadBefore = m.LoadBefore.Count > 0 ? m.LoadBefore : null,
        incompatibleWith = m.IncompatibleWith.Count > 0 ? m.IncompatibleWith : null,
        loadFolders = m.HasLoadFolders ? new { sections = m.LoadFolderSections, hasTarget = m.HasTargetFolders } : null,
        steam = m.IsSteam,
        duplicates = m.DuplicateCount > 1 ? m.DuplicateCount : (int?)null
    };

    [McpServerTool(Name = "list_mods", ReadOnly = true, Idempotent = true),
     Description("列出某版本的模组清单：packageId、名称、目录、是否启用及其在排序中的位置、supportedVersions 是否覆盖目标版本、依赖、loadAfter/loadBefore、LoadFolders 分段、是否工坊目录、是否存在重复 packageId。支持按名称/包名正则过滤。")]
    public static string ListMods(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("按名称或 packageId 的正则过滤，可选")] string? filter = null,
        [Description("只看已启用的模组，默认 false")] bool onlyActive = false,
        [Description("最多返回多少条，默认 60")] int limit = 60,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var cat = LoadoutCatalog.Build(Root(root), version);
        IEnumerable<ModMeta> q = cat.Mods;
        if (onlyActive) q = q.Where(m => m.Active);
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var rx = new Regex(filter, RegexOptions.IgnoreCase);
            q = q.Where(m => rx.IsMatch(m.Name) || rx.IsMatch(m.PackageId) || rx.IsMatch(m.Folder));
        }
        var list = q.OrderBy(m => m.Active ? m.OrderIndex : int.MaxValue).ThenBy(m => m.Name).ToList();

        return Json(new
        {
            version,
            modsConfigVersion = cat.ModsConfigVersion,
            total = cat.Mods.Count,
            active = cat.Mods.Count(m => m.Active),
            matched = list.Count,
            cache = new { fromCache = cat.FromCache, buildMs = cat.BuildMs },
            mods = list.Take(limit).Select(ModDto).ToArray()
        });
    }

    [McpServerTool(Name = "check_load_order", ReadOnly = true, Idempotent = true),
     Description("体检当前排序：重复 packageId、缺依赖、依赖未启用、依赖排在依赖方之后、版本不符、loadAfter/loadBefore 违规、声明不兼容却同时启用、以及有模组排在 Core 之前。返回按严重程度排序的问题清单与分类计数。")]
    public static string CheckLoadOrder(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("最多返回多少条问题，默认 40")] int top = 40,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var cat = LoadoutCatalog.Build(Root(root), version);
        var issues = LoadoutAnalyzer.CheckOrder(cat);

        var byCode = issues.GroupBy(i => i.Code)
            .Select(g => new { code = g.Key, severity = g.First().Severity, count = g.Count() })
            .OrderByDescending(x => x.count)
            .ToArray();

        return Json(new
        {
            version,
            active = cat.Mods.Count(m => m.Active),
            errors = issues.Count(i => i.Severity == "error"),
            warnings = issues.Count(i => i.Severity == "warning"),
            byCode,
            environment = RimArcho.Describe(Root(root), version),
            issues = issues.Take(top).Select(i => new
            {
                severity = i.Severity,
                code = i.Code,
                packageId = i.PackageId,
                mod = i.Mod,
                position = i.Position,
                message = i.Message
            }).ToArray(),
            verdict = issues.Any(i => i.Severity == "error")
                ? "有硬错误：依赖/重复包名问题会让游戏加载出缺 Def，需先修"
                : issues.Count > 0 ? "只有警告，可以启动" : "没有发现排序问题"
        });
    }

    [McpServerTool(Name = "check_save", ReadOnly = true, Idempotent = true),
     Description("检查存档能否在当前配置下载入：解压 .rws、读 meta 里的 modIds，与当前 ModsConfig 求差集，给出「存档用了但没启用」「启用了但存档没有」「存档里的模组本机根本没装」三类结果和风险判定。不传路径时取该版本最新存档。")]
    public static string CheckSave(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("存档绝对路径，.rws；不传则取 Saves 目录最新一份")] string? path = null,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var savesDir = Path.Combine(r, version + "-SaveData", "Saves");
        if (string.IsNullOrWhiteSpace(path))
        {
            if (!Directory.Exists(savesDir))
                return Json(new { error = "saves_dir_not_found", savesDir });
            var latest = new DirectoryInfo(savesDir).GetFiles("*.rws")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (latest == null) return Json(new { error = "no_save_found", savesDir });
            path = latest.FullName;
        }

        var save = LoadoutAnalyzer.ReadSave(path);
        if (!string.IsNullOrEmpty(save.ParseError))
            return Json(new { error = "save_parse_failed", path, message = save.ParseError });

        var cat = LoadoutCatalog.Build(r, version);
        var active = new HashSet<string>(cat.ActiveIds, StringComparer.OrdinalIgnoreCase);
        var inSave = new HashSet<string>(save.ModIds, StringComparer.OrdinalIgnoreCase);

        var missingFromConfig = save.ModIds.Where(id => !active.Contains(id)).ToList();
        var extraInConfig = cat.ActiveIds.Where(id => !inSave.Contains(id)).ToList();
        var notInstalled = missingFromConfig.Where(id => cat.ByPackage(id) == null).ToList();

        return Json(new
        {
            version,
            save = new
            {
                path,
                name = save.Name,
                gameVersion = save.GameVersion,
                modCount = save.ModCount,
                sizeBytes = new FileInfo(path).Length
            },
            config = new
            {
                modsConfigVersion = cat.ModsConfigVersion,
                activeCount = cat.ActiveIds.Count
            },
            missingFromConfig = missingFromConfig.Select(id => new
            {
                packageId = id,
                installed = cat.ByPackage(id) != null,
                name = cat.ByPackage(id)?.Name
            }).ToArray(),
            extraInConfig = extraInConfig.Take(30).ToArray(),
            notInstalled,
            verdict = missingFromConfig.Count == 0
                ? "存档的模组全在启用列表里，可以载入"
                : notInstalled.Count > 0
                    ? $"有 {notInstalled.Count} 个模组本机没装（或 packageId 变了），载入会缺 Def"
                    : $"有 {missingFromConfig.Count} 个模组装了但没启用，载入会缺内容"
        });
    }

    [McpServerTool(Name = "sort_plan", ReadOnly = true, Idempotent = true),
     Description("预演排序：把 ModsConfig 复制到临时目录，用项目里的 RimDoctorAutoSort.ps1 在副本上试跑，返回它会搬动哪些模组（原位置→新位置）以及脚本给出的警告。不碰真实配置。")]
    public static string SortPlan(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("用旧的 tier 大重排模式，默认 false（基线最小位移）")] bool tiered = false,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var cat = LoadoutCatalog.Build(r, version, force: true);
        if (!File.Exists(cat.ModsConfigPath))
            return Json(new { error = "mods_config_not_found", path = cat.ModsConfigPath });

        var tempDir = Path.Combine(LoadoutCatalog.StateDir(r), "plan_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(tempDir);
        var tmpCfg = Path.Combine(tempDir, "ModsConfig.xml");
        try
        {
            File.Copy(cat.ModsConfigPath, tmpCfg, true);
            var run = SortRunner.Run(r, version, tmpCfg, apply: true, tiered: tiered, saveBaseline: false, force: true);
            var newIds = LoadoutCatalog.ReadActiveIds(tmpCfg, out _);
            var before = cat.ActiveIds;

            var moves = new List<object>();
            for (int i = 0; i < newIds.Count; i++)
            {
                var oldIdx = before.FindIndex(x => x.Equals(newIds[i], StringComparison.OrdinalIgnoreCase));
                if (oldIdx != i && oldIdx >= 0)
                    moves.Add(new
                    {
                        packageId = newIds[i],
                        name = cat.ByPackage(newIds[i])?.Name,
                        from = oldIdx + 1,
                        to = i + 1
                    });
            }

            return Json(new
            {
                version,
                tiered,
                exitCode = run.ExitCode,
                scriptAppliedToCopy = run.Applied,
                beforeCount = before.Count,
                afterCount = newIds.Count,
                sameSet = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase)
                    .SetEquals(newIds),
                moveCount = moves.Count,
                moves = moves.Take(60).ToArray(),
                warnings = string.IsNullOrWhiteSpace(run.Warnings) ? null : run.Warnings,
                durationMs = run.DurationMs,
                environment = RimArcho.Describe(r, version),
                note = "这是副本上的预演结果，真实 ModsConfig 未被修改"
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [McpServerTool(Name = "sort_apply", Idempotent = false),
     Description("把 RimDoctorAutoSort.ps1 -Apply 真正套用到 ModsConfig.xml（脚本自己会备份并读回校验；游戏在跑时会拒绝写入）。必须显式传 confirm=true 才会执行。返回是否写入成功、备份路径、搬动条数与脚本输出尾部。")]
    public static string SortApply(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("必须显式传 true 才执行写操作")] bool confirm = false,
        [Description("用旧的 tier 大重排模式，默认 false")] bool tiered = false,
        [Description("游戏在运行时也强制写入，默认 false（不建议）")] bool force = false,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        if (!confirm)
            return Json(new
            {
                error = "confirmation_required",
                message = "写 ModsConfig 会影响下次启动的加载顺序。确认要执行请传 confirm=true；只想看会搬什么先用 sort_plan。"
            });

        var r = Root(root);
        var cat = LoadoutCatalog.Build(r, version, force: true);
        var before = cat.ActiveIds.ToList();
        var run = SortRunner.Run(r, version, cat.ModsConfigPath, apply: true, tiered: tiered, saveBaseline: false, force: force);
        var after = LoadoutCatalog.ReadActiveIds(cat.ModsConfigPath, out _);

        var moves = 0;
        for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
            if (!string.Equals(before[i], after[i], StringComparison.OrdinalIgnoreCase)) moves++;

        return Json(new
        {
            version,
            exitCode = run.ExitCode,
            applied = run.Applied,
            backup = string.IsNullOrEmpty(run.BackupPath) ? null : run.BackupPath,
            beforeCount = before.Count,
            afterCount = after.Count,
            changedPositions = moves,
            stdoutTail = Tail(run.StdOut, 25),
            stderr = string.IsNullOrWhiteSpace(run.StdErr) ? null : Tail(run.StdErr, 10),
            durationMs = run.DurationMs
        });
    }

    [McpServerTool(Name = "save_baseline", Idempotent = false),
     Description("更新「已知可玩」基线文件（RimDoctorAutoSort.ps1 -SaveBaseline）。按项目规矩：必须先确认存档能正常载入才能更新基线，所以必须同时传 confirm=true 与 saveVerified=true，否则拒绝执行。")]
    public static string SaveBaseline(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("必须显式传 true")] bool confirm = false,
        [Description("必须确认这份顺序下的存档已经成功载入过")] bool saveVerified = false,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        if (!confirm || !saveVerified)
            return Json(new
            {
                error = "guarded_operation",
                message = "基线是回滚依据，只有存档确认能载入后才能更新。请先在游戏里载入存档、确认没有缺 Def，再同时传 confirm=true 和 saveVerified=true。",
                confirm,
                saveVerified
            });

        var r = Root(root);
        var cat = LoadoutCatalog.Build(r, version, force: true);
        var run = SortRunner.Run(r, version, cat.ModsConfigPath, apply: false, tiered: false, saveBaseline: true, force: true);

        return Json(new
        {
            version,
            exitCode = run.ExitCode,
            saved = run.StdOut.Contains("基線") || run.StdOut.Contains("基线") || run.StdOut.Contains("baseline", StringComparison.OrdinalIgnoreCase),
            stdoutTail = Tail(run.StdOut, 20),
            stderr = string.IsNullOrWhiteSpace(run.StdErr) ? null : Tail(run.StdErr, 10),
            durationMs = run.DurationMs
        });
    }

    private static string Tail(string s, int lines)
    {
        var arr = s.Split('\n').Where(l => l.Trim().Length > 0).ToArray();
        return string.Join("\n", arr.Skip(Math.Max(0, arr.Length - lines)));
    }
}





