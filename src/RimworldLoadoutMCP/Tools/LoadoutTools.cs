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
     Description("体检当前排序：重复 packageId、缺依赖、依赖未启用、依赖排在依赖方之后、版本不符、loadAfter/loadBefore 违规、声明不兼容却同时启用、以及有模组排在 Core 之前。About.xml 自相矛盾（既依赖 X 又 loadBefore X）的按依赖排并单列说明；_State\\loadorder-exceptions.json 里登记的已知例外降为 info、列在 waived。返回按严重程度排序的问题清单与分类计数。")]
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
            waivedCount = issues.Count(i => i.Waived),
            byCode,
            environment = RimArcho.Describe(Root(root), version),
            // 两个工具都会报"装了但没启用""缺依赖"。RimArcho 会真的合并 Def、模拟 PatchOperation，
            // 所以它报的 Def/Patch 级结论比这里的更细；这里只保证 packageId 与排序约束这一层。
            authority = RimArcho.ManagesModsConfig(Root(root), version)
                ? new
                {
                    defAndPatch = "RimArcho 的 problems —— 它合并 Def、模拟 PatchOperations，比这里细",
                    packageIdAndOrder = "本工具 —— check_shadow 覆盖未启用副本，RimArcho 的 problems 不看这一层"
                }
                : null,
            issues = issues.Where(i => !i.Waived).Take(top).Select(i => new
            {
                severity = i.Severity,
                code = i.Code,
                packageId = i.PackageId,
                mod = i.Mod,
                position = i.Position,
                message = i.Message
            }).ToArray(),
            waived = issues.Where(i => i.Waived).Select(i => new
            {
                code = i.Code,
                packageId = i.PackageId,
                mod = i.Mod,
                position = i.Position,
                reason = i.Reason
            }).ToArray(),
            verdict = issues.Any(i => i.Severity == "error")
                ? "有硬错误：依赖/重复包名问题会让游戏加载出缺 Def，需先修"
                : issues.Any(i => i.Severity == "warning") ? "只有警告，可以启动" : "没有发现排序问题"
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
        var savesDir = Path.Combine(LoadoutCatalog.GameDataDir(r, version), "Saves");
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
        var workshop = WorkshopIndex.Get(r);
        var active = new HashSet<string>(cat.ActiveIds, StringComparer.OrdinalIgnoreCase);
        var inSave = new HashSet<string>(save.ModIds, StringComparer.OrdinalIgnoreCase);

        var missingFromConfig = save.ModIds.Where(id => !active.Contains(id)).ToList();
        var extraInConfig = cat.ActiveIds.Where(id => !inSave.Contains(id)).ToList();

        bool InModsDir(string id) => cat.ByPackage(id) != null;
        bool InWorkshop(string id) => !InModsDir(id) && workshop.ByPackage(id) != null;
        bool Installed(string id) => InModsDir(id) || InWorkshop(id);

        var notInstalled = missingFromConfig.Where(id => !Installed(id)).ToList();
        var workshopOnly = missingFromConfig.Where(InWorkshop).ToList();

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
                installed = Installed(id),
                source = InModsDir(id) ? "mods_dir" : InWorkshop(id) ? "workshop" : "missing",
                name = cat.ByPackage(id)?.Name ?? workshop.ByPackage(id)?.Name
            }).ToArray(),
            extraInConfig = extraInConfig.Take(30).ToArray(),
            notInstalled,
            workshopOnly = workshopOnly.Select(id =>
            {
                var w = workshop.ByPackage(id)!;
                return new
                {
                    packageId = id,
                    name = w.Name,
                    workshopId = w.Folder,
                    supportedVersions = w.SupportedVersions.ToArray(),
                    supportsTarget = w.SupportedVersions.Count == 0 || w.SupportedVersions.Contains(version)
                };
            }).ToArray(),
            workshopIndex = new
            {
                found = workshop.Found,
                contentDir = workshop.ContentDir,
                indexed = workshop.Mods.Count,
                fromCache = workshop.FromCache,
                error = workshop.Error
            },
            verdict = missingFromConfig.Count == 0
                ? "存档的模组全在启用列表里，可以载入"
                : notInstalled.Count > 0
                    ? $"有 {notInstalled.Count} 个模组本机没装（或 packageId 变了），载入会缺 Def"
                    : workshopOnly.Count > 0
                        ? $"有 {workshopOnly.Count} 个模组在工坊里有、但没启用；勾上对应的工坊模组即可，不算缺装"
                        : $"有 {missingFromConfig.Count} 个模组装了但没启用，载入会缺内容"
        });
    }

    [McpServerTool(Name = "sort_plan", ReadOnly = true, Idempotent = true),
     Description("预演排序：把 ModsConfig 复制到临时目录，用项目里的 RimDoctorAutoSort.ps1 在副本上试跑，返回它会搬动哪些模组（原位置→新位置）以及脚本给出的警告。不碰真实配置。")]
    public static string SortPlan(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("用旧的 tier 大重排模式，默认 false（基线最小位移）")] bool tiered = false,
        [Description("把 About.xml 声明的依赖/loadAfter 当硬约束，默认 false（只警告、不搬动）")] bool strict = false,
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
            var run = SortRunner.Run(r, version, tmpCfg, apply: true, tiered: tiered, saveBaseline: false, force: true, strict: strict);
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
                strict,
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
                rimArchoNote = RimArcho.ManagesModsConfig(r, version)
                    ? "预演结果本身有效，但 ModsConfig 由 RimArcho 管理：真要落盘，先决定用 archo sort + save，还是 sort_apply 里加 overrideRimArcho=true 并在 RimArcho 里按 L 读回。"
                    : null,
                note = "这是副本上的预演结果，真实 ModsConfig 未被修改"
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [McpServerTool(Name = "sort_apply", Idempotent = false),
     Description("把 RimDoctorAutoSort.ps1 -Apply 真正套用到 ModsConfig.xml（脚本自己会备份并读回校验；游戏在跑时会拒绝写入）。必须显式传 confirm=true 才会执行。RimArcho 也写这份配置时默认拒绝，要传 overrideRimArcho=true。返回是否写入成功、备份路径、搬动条数与脚本输出尾部。")]
    public static string SortApply(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("必须显式传 true 才执行写操作")] bool confirm = false,
        [Description("用旧的 tier 大重排模式，默认 false")] bool tiered = false,
        [Description("把 About.xml 声明的依赖/loadAfter 当硬约束去搬动，默认 false（基线最小位移，只警告）")] bool strict = false,
        [Description("游戏在运行时也强制写入，默认 false（不建议）")] bool force = false,
        [Description("RimArcho 管理这份 ModsConfig 时也照写，默认 false；写完要在 RimArcho 里重新读取配置")] bool overrideRimArcho = false,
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

        // RimArcho 有两个工具（edit_loadout / save_loadout）会写同一个文件，而且它写的是自己的
        // workspace 副本。这里默认让路，把"谁来排"这个决定交回调用方，而不是两个工具轮流覆盖。
        if (RimArcho.ManagesModsConfig(r, version) && !overrideRimArcho)
            return Json(new
            {
                error = "managed_by_rimarcho",
                backup = RimArcho.BackupPath(r, version),
                message = RimArcho.ConflictSummary,
                options = new[]
                {
                    "用它排：archo sort 之后再 archo save（顺序、依赖、备份都在它那边算，我们只读结果）",
                    "确实要在这里写：传 confirm=true + overrideRimArcho=true；写完后在 RimArcho 里重新载入这份 ModsConfig（TUI 里按 L），否则它下一次 save 会覆盖"
                },
                environment = RimArcho.Describe(r, version)
            });

        var before = cat.ActiveIds.ToList();
        var run = SortRunner.Run(r, version, cat.ModsConfigPath, apply: true, tiered: tiered, saveBaseline: false, force: force, strict: strict);
        var after = LoadoutCatalog.ReadActiveIds(cat.ModsConfigPath, out _);

        var moves = 0;
        for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
            if (!string.Equals(before[i], after[i], StringComparison.OrdinalIgnoreCase)) moves++;

        return Json(new
        {
            version,
            strict,
            exitCode = run.ExitCode,
            applied = run.Applied,
            backup = string.IsNullOrEmpty(run.BackupPath) ? null : run.BackupPath,
            beforeCount = before.Count,
            afterCount = after.Count,
            changedPositions = moves,
            // 覆盖写之后 RimArcho 的副本一定过期了：要么它下次 save 覆盖我们，要么用户按 L 读回我们。
            rimArchoWorkspaceStale = RimArcho.ManagesModsConfig(r, version),
            environment = RimArcho.Describe(r, version),
            stdoutTail = Tail(run.StdOut, 25),
            stderr = string.IsNullOrWhiteSpace(run.StdErr) ? null : Tail(run.StdErr, 10),
            durationMs = run.DurationMs
        });
    }

    [McpServerTool(Name = "save_baseline", Idempotent = false),
     Description("更新「已知可玩」基线文件（RimDoctorAutoSort.ps1 -SaveBaseline），并顺手刷新内容指纹台账。按项目规矩：必须先确认存档能正常载入才能更新基线，所以必须同时传 confirm=true 与 saveVerified=true，否则拒绝执行。")]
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
        var run = SortRunner.Run(r, version, cat.ModsConfigPath, apply: false, tiered: false, saveBaseline: true, force: true, strict: false);
        var saved = run.StdOut.Contains("基線") || run.StdOut.Contains("基线") || run.StdOut.Contains("baseline", StringComparison.OrdinalIgnoreCase);

        // 基线成立的同时记一份内容指纹：以后哪个模组的 DLL 变了、或者同一个 packageId 冒出第二份，
        // check_fingerprint 就能指出来。这一步是纯读取 + 写自己的状态文件，不动 ModsConfig。
        string? fingerprint = null;
        if (saved && run.ExitCode == 0)
        {
            try
            {
                var ledger = ModGuard.Capture(cat);
                ModGuard.SaveLedger(r, version, ledger);
                fingerprint = $"已记录 {ledger.Entries.Count} 个启用模组的内容指纹（{ledger.Entries.Sum(e => e.DllCount)} 个程序集，{ledger.Entries.Sum(e => e.ResCount)} 个资源文件）";
            }
            catch (Exception ex)
            {
                fingerprint = "指纹记录失败：" + ex.Message;
            }
        }

        return Json(new
        {
            version,
            exitCode = run.ExitCode,
            saved,
            fingerprint,
            stdoutTail = Tail(run.StdOut, 20),
            stderr = string.IsNullOrWhiteSpace(run.StdErr) ? null : Tail(run.StdErr, 10),
            durationMs = run.DurationMs
        });
    }

    [McpServerTool(Name = "check_shadow", ReadOnly = true, Idempotent = true),
     Description("查 packageId 顶替（供应链攻击的入口）：列出所有共用同一个 packageId 的副本——包括没启用的那份，因为游戏按 packageId 找模组、按目录枚举顺序取第一个，未启用的副本也可能顶掉你要的那份。附带三个旁证：工坊 ID 与目录号是否一致（转载改包的痕迹）、工坊副本与本地副本是否并存、packageId 形状是否异常。只读，不改任何文件。")]
    public static string CheckShadow(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("最多返回多少组冲突，默认 30")] int top = 30,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var cat = LoadoutCatalog.Build(r, version);
        var workshop = WorkshopIndex.Get(r);

        // 顶替分组不能只看版本 Mods 目录：工坊 content 目录里的副本同样会被游戏按 packageId 检索到。
        // 把两边副本合并去重后再分组，跨目录（工坊 ↔ 本地、两份都在工坊）的撞车才漏不掉。
        var all = new List<ModMeta>(cat.Mods);
        var seen = new HashSet<string>(cat.Mods.Select(m => NormalizeDirKey(m.Dir)), StringComparer.OrdinalIgnoreCase);
        foreach (var w in workshop.Mods)
        {
            var meta = LoadoutCatalog.ReadMeta(w.Dir, version);
            if (!seen.Add(NormalizeDirKey(meta.Dir))) continue;
            meta.Source = "workshop";
            all.Add(meta);
        }

        // 工坊副本 ReadMeta 不读 ModsConfig，这里按启用清单补标；启用状态只影响风险分级，不改分组。
        foreach (var m in all)
        {
            if (m.Active) continue;
            var idx = cat.ActiveIds.FindIndex(a => string.Equals(a, m.PackageId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) { m.Active = true; m.OrderIndex = idx; }
        }

        var report = ModGuard.BuildShadow(cat, all);

        return Json(new
        {
            version,
            active = report.Active,
            total = report.Total,
            high = report.High,
            medium = report.Medium,
            suspiciousIds = report.Suspicious.Count,
            groups = report.Groups.Take(top).Select(g => new
            {
                packageId = g.PackageId,
                packageKnownBad = KnownBad.PackageNote(r, g.PackageId),
                risk = g.Risk,
                why = g.Why,
                copies = g.Copies.Select(c => new
                {
                    folder = c.Folder,
                    dir = c.Dir,
                    realPath = c.RealPath,
                    idEnabled = c.IdEnabled,
                    enumerationIndex = c.EnumerationIndex,
                    steam = c.Steam,
                    publishedFileId = c.PublishedFileId,
                    workshopKnownBad = KnownBad.WorkshopNote(r, c.PublishedFileId),
                    publishedMatchesFolder = c.PublishedMatchesFolder,
                    name = c.Name,
                    source = c.Source
                }).ToArray()
            }).ToArray(),
            suspicious = report.Suspicious.Take(top).Select(s => new
            {
                packageId = s.PackageId,
                folder = s.Folder,
                reason = s.Reason
            }).ToArray(),
            howToRead = new
            {
                enumerationIndex = "本机枚举顺序（越小越先被看到）。游戏同样按目录顺序取第一个匹配的副本，所以这个顺序就是危险顺序。",
                idEnabled = "这个 packageId 在 ModsConfig.xml 里是否启用；true 意味着冲突真的会发生在加载路径上。",
                risk = "high=会真的影响加载（含工坊 ID 对不上）；medium=目前都没启用，勾上就会变 high。"
            },
            verdict = report.High > 0
                ? $"有 {report.High} 组 packageId 会在加载路径上撞车，先处理再启动游戏"
                : report.Medium > 0
                    ? $"有 {report.Medium} 组休眠冲突（相关 id 当前未启用），别急着启用它们"
                    : "没有发现 packageId 撞车"
        });
    }

    [McpServerTool(Name = "check_fingerprint", ReadOnly = true, Idempotent = true),
     Description("拿当前模组内容和「上次验证过的样子」比对：清单里的模组程序集（DLL/.rimunity）与资源文件（XML/贴图/音频/配置）是否被换过、同一个 packageId 是否冒出了新副本、有没有目录被整包换成另一个 packageId。常态只做文件枚举（便宜），只有数量/字节/时间戳变了才算哈希定案。台账由 save_baseline 生成；还没台账时可用 seed=true 先拍一张当前快照作为起点。只读，不改 ModsConfig。")]
    public static string CheckFingerprint(
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("还没有台账时，传 true 用当前状态建立起点快照（纯观测，不改任何配置）")] bool seed = false,
        [Description("最多返回多少条变化，默认 40")] int top = 40,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var cat = LoadoutCatalog.Build(r, version);
        var ledger = ModGuard.LoadLedger(r, version);

        if (ledger == null)
        {
            if (!seed)
                return Json(new
                {
                    version,
                    error = "no_ledger",
                    message = "还没有指纹台账。正常流程是：确认存档能载入 → save_baseline(confirm=true, saveVerified=true)，台账会跟着基线一起生成。只想先拍一张当前快照做起点，可以传 seed=true。",
                    ledgerPath = ModGuard.LedgerPath(r, version)
                });

            var fresh = ModGuard.Capture(cat);
            ModGuard.SaveLedger(r, version, fresh);
            return Json(new
            {
                version,
                seeded = true,
                entries = fresh.Entries.Count,
                dlls = fresh.Entries.Sum(e => e.DllCount),
                bytes = fresh.Entries.Sum(e => e.DllBytes),
                resources = fresh.Entries.Sum(e => e.ResCount),
                resourceBytes = fresh.Entries.Sum(e => e.ResBytes),
                ledgerPath = ModGuard.LedgerPath(r, version),
                note = "起点快照只代表「现在长这样」，不代表「这样是干净的」。要判定干净，得先跑 scan_mod。"
            });
        }

        var diff = ModGuard.Compare(cat, ledger);
        var changes = diff.Changes.OrderBy(c => c.Kind == "shadow" ? 0 : c.Kind == "repackaged" ? 1 : 2)
            .ThenBy(c => c.PackageId).ToList();

        return Json(new
        {
            version,
            ledger = new { createdAt = ledger.CreatedAt, entries = ledger.Entries.Count },
            compared = diff.Compared,
            hashed = diff.Hashed,
            changed = diff.Count("changed"),
            shadow = diff.Count("shadow"),
            repackaged = diff.Count("repackaged"),
            gone = diff.Gone.Count,
            newlyEnabled = diff.NewlyEnabled.Count,
            changes = changes.Take(top).Select(c => new
            {
                kind = c.Kind,
                packageId = c.PackageId,
                folder = c.Folder,
                dir = c.Dir,
                detail = c.Detail
            }).ToArray(),
            goneIds = diff.Gone.Take(top).ToArray(),
            newlyEnabledIds = diff.NewlyEnabled.Take(top).ToArray(),
            verdict = diff.Count("shadow") > 0 || diff.Count("repackaged") > 0
                ? "有 packageId 层面的异常（新副本或被整包换名），先查清楚再启动游戏"
                : diff.Count("changed") > 0
                    ? "有模组内容（程序集/资源）变了。如果这些模组你刚更新过就正常；否则先用 scan_mod 看一遍"
                    : "与台账一致"
        });
    }

    [McpServerTool(Name = "workshop_info", ReadOnly = true, Idempotent = true),
     Description("按工坊 publishedFileId 取公开元数据：标题、作者 SteamID、订阅数、好评/差评、评分、浏览量、创建/更新时间。默认离线返回 noop_source；把 RIMWORLD_WORKSHOP_ONLINE 设为 1 才联网。联网数据只作线索，不能单独定高危。")]
    public static string WorkshopInfo(
        [Description("工坊 publishedFileId（About.xml 里的 publishedFileId）")] string publishedFileId)
    {
        var source = WorkshopSourceFactory.Default;
        var info = source.GetAsync(publishedFileId, CancellationToken.None).GetAwaiter().GetResult();
        return Json(new { publishedFileId, info });
    }

    [McpServerTool(Name = "av_check", ReadOnly = true, Idempotent = true),
     Description("调用本机已装的杀软（Kaspersky avp.com）对单个文件做一次只读扫描：固定 /i0 只报告，不解毒、不删除。默认返回 noop_source；把 RIMWORLD_AV_CHECK 设为 1 才调用。引擎检出只是弱线索，不能单独定高危；解析不出威胁名时只附报告摘录。")]
    public static string AvCheck(
        [Description("要检查的文件完整路径（通常是模组目录下的 DLL / exe）")] string filePath)
    {
        var source = AvVerdictSourceFactory.Default;
        var verdict = source.CheckAsync(filePath, CancellationToken.None).GetAwaiter().GetResult();
        return Json(new { filePath, verdict });
    }

    [McpServerTool(Name = "av_scan_all", ReadOnly = true, Idempotent = true),
     Description("批量对模组目录里的代码与可执行文件跑本机杀软判定：遍历所选源（默认本地 Mods + 工坊全部）下每个模组的 DLL/.rimunity/exe/scr/com/pif/msi/cpl，逐个走 av_check 同一套缓存判定。默认 noop_source；RIMWORLD_AV_CHECK=1 才调引擎。串行调用，复用按文件哈希的 7 天本地缓存。引擎检出只是弱线索，不能单独定高危；返回计数与按检出优先排序的明细。")]
    public static string AvScanAll(
        [Description("扫描源：all=本地 Mods + 工坊全部（默认）；catalog=仅版本 Mods；workshop=仅工坊；也可直接传目录路径，多个用 ; 分隔")] string source = "all",
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("每个模组最多扫描几个文件，默认 20，防止单个模组卡死整批")] int maxFilesPerMod = 20,
        [Description("最多返回多少条明细，默认 50")] int top = 50,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var mods = ResolveAvSource(source, r, version);
        var av = AvVerdictSourceFactory.Default;

        var details = new List<AvDetail>();
        int detected = 0, clean = 0, unknown = 0, noop = 0, unavailable = 0;

        foreach (var mod in mods)
        {
            List<string> files;
            try { files = EnumerateAvScannable(mod.Dir, maxFilesPerMod); }
            catch { continue; }

            foreach (var file in files)
            {
                AvVerdict? v;
                try { v = av.CheckAsync(file, CancellationToken.None).GetAwaiter().GetResult(); }
                catch (Exception e)
                {
                    unavailable++;
                    details.Add(new AvDetail(mod.PackageId, mod.Name, mod.Folder, mod.Source ?? "mods_dir",
                        Path.GetRelativePath(mod.Dir, file), "error", null, null, e.GetType().Name));
                    continue;
                }

                var state = v?.State;
                var reason = v?.UnavailableReason;
                if (state == "detected") detected++;
                else if (state == "clean") clean++;
                else if (state == "unknown") unknown++;
                else if (reason == "noop_source") noop++;
                else unavailable++;

                details.Add(new AvDetail(
                    mod.PackageId, mod.Name, mod.Folder, mod.Source ?? "mods_dir",
                    Path.GetRelativePath(mod.Dir, file), state, v?.DetectedCount,
                    v?.Threats?.Select(t => new { threatName = t.ThreatName, reportExcerpt = t.ReportExcerpt }).ToArray(),
                    reason));
            }
        }

        var ordered = details
            .OrderByDescending(d => d.State == "detected")
            .ThenBy(d => d.PackageId)
            .ToList();

        return Json(new
        {
            version,
            modsScanned = mods.Count,
            filesScanned = details.Count,
            counts = new { detected, clean, unknown, noop, unavailable, error = details.Count(d => d.State == "error") },
            details = ordered.Take(top),
            note = "引擎命中只是弱线索：混淆器/预加载类模组常被误报。命中只说明引擎匹配上某个形状，不等于恶意；需与离线静态特征（scan_mod / check_shadow / 越界规则）一起看。未开 RIMWORLD_AV_CHECK 时全部为 noop_source。"
        });
    }

    private sealed record AvDetail(
        string PackageId, string ModName, string Folder, string Source,
        string File, string? State, int? DetectedCount, object? Threats, string? UnavailableReason);

    private static readonly HashSet<string> AvScannableExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".rimunity", ".exe", ".scr", ".com", ".pif", ".msi", ".cpl"
    };

    private static List<string> EnumerateAvScannable(string dir, int maxFiles)
    {
        var files = new List<string>();
        if (!Directory.Exists(dir)) return files;
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
        {
            if (!AvScannableExt.Contains(Path.GetExtension(f))) continue;
            files.Add(f);
            if (files.Count >= maxFiles) break;
        }
        return files;
    }

    private static List<ModMeta> ResolveAvSource(string src, string root, string version)
    {
        if (src.Equals("workshop", StringComparison.OrdinalIgnoreCase))
            return ResolveSource("workshop", root, version);
        if (src.Equals("catalog", StringComparison.OrdinalIgnoreCase))
            return ResolveSource("catalog", root, version);
        if (string.IsNullOrWhiteSpace(src) || src.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            var list = LoadoutCatalog.Build(root, version).Mods.ToList();
            var seen = new HashSet<string>(list.Select(m => NormalizeDirKey(m.Dir)), StringComparer.OrdinalIgnoreCase);
            foreach (var w in WorkshopIndex.Get(root).Mods)
            {
                var m = LoadoutCatalog.ReadMeta(w.Dir, version);
                if (seen.Add(NormalizeDirKey(m.Dir))) list.Add(m);
            }
            return list;
        }
        return ResolveSource(src, root, version);
    }

    [McpServerTool(Name = "compat_plan", ReadOnly = true, Idempotent = true),
     Description("升级体检：把当前模组列表按「从旧版本升到目标版本（默认 1.7）」的可行性分级。数据取自 catalog 元数据 + _State\\build\\audit_<ver>.csv 的 DLL 审计结果。分级：ready 已支持 / dll_clean 可直接升 / xml_versioned 补 LoadFolders / xml_only 纯 XML / dll_risky 签名漂移要实测 / dll_broken 硬缺失升不了。只读，不改任何文件。")]
    public static string CompatPlan_(
        [Description("目标游戏版本，默认 1.7")] string version = "1.7",
        [Description("源版本，仅用于报告文案，默认 1.6")] string fromVersion = "1.6",
        [Description("扫描源：catalog=当前版本的 Mods 目录（默认）；workshop=工坊里全部模组；也可以直接传目录路径，多个用 ; 分隔")] string source = "catalog",
        [Description("只看某个分组，如 dll_broken；不传则全部")] string? grade = null,
        [Description("最多返回多少条明细，默认 40")] int top = 40,
        [Description("可选：某个存档路径；给了就额外统计这份存档涉及的模组升级风险")] string? save = null,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var src = string.IsNullOrWhiteSpace(source) ? "catalog" : source.Trim();
        var mods = ResolveSource(src, r, version);
        var rows = CompatPlan.Build(mods, r, version);

        var byGrade = rows.GroupBy(x => x.Grade)
            .OrderBy(g => CompatPlan.GradeRank(g.Key))
            .Select(g => new
            {
                grade = g.Key,
                label = CompatPlan.GradeLabel(g.Key),
                count = g.Count()
            }).ToArray();

        var filtered = string.IsNullOrWhiteSpace(grade)
            ? rows
            : rows.Where(x => string.Equals(x.Grade, grade, StringComparison.OrdinalIgnoreCase)).ToList();

        object? saveImpact = null;
        if (!string.IsNullOrWhiteSpace(save) && File.Exists(save))
        {
            var info = LoadoutAnalyzer.ReadSave(save!);
            var inSave = new HashSet<string>(info.ModIds, StringComparer.OrdinalIgnoreCase);
            var involved = rows.Where(x => inSave.Contains(x.PackageId)).ToList();
            var missing = info.ModIds.Where(id => rows.All(x => !string.Equals(x.PackageId, id, StringComparison.OrdinalIgnoreCase))).ToList();
            saveImpact = new
            {
                path = save,
                modCount = info.ModIds.Count,
                covered = involved.Count,
                notInCurrentList = missing.Take(20).ToArray(),
                byGrade = involved.GroupBy(x => x.Grade)
                    .OrderBy(g => CompatPlan.GradeRank(g.Key))
                    .Select(g => new { grade = g.Key, label = CompatPlan.GradeLabel(g.Key), count = g.Count() }).ToArray(),
                blockers = involved.Where(x => x.Grade == "dll_broken")
                    .Select(x => new { x.PackageId, x.Name, x.Reason }).Take(20).ToArray()
            };
        }

        var auditPath = CompatPlan.CsvPath(r, version);
        return Json(new
        {
            version,
            fromVersion,
            source = src,
            total = rows.Count,
            audit = new
            {
                path = auditPath,
                exists = File.Exists(auditPath),
                covered = CompatPlan.ReadAudit(r, version).Count,
                note = File.Exists(auditPath) ? null : "没有审计结果，DLL 分级会全部落到 dll_clean；先跑 build MCP 的 audit_mods"
            },
            byGrade,
            saveImpact,
            rows = filtered.Take(top).Select(x => new
            {
                x.PackageId,
                x.Name,
                x.Grade,
                gradeLabel = CompatPlan.GradeLabel(x.Grade),
                x.Reason,
                x.SupportedVersions,
                x.HasDll,
                x.DllErrors,
                x.AuditBuilds,
                x.MaxErrors,
                x.HasTargetDir,
                x.HasLoadFolders,
                x.HasTargetFolderSection
            }).ToArray(),
            verdict = rows.Any(x => x.Grade == "dll_broken")
                ? $"有 {rows.Count(x => x.Grade == "dll_broken")} 个模组 DLL 引用了 {version} 里不存在的类型/成员，这些是升级的硬阻塞"
                : "没有硬阻塞，剩下的靠 LoadFolders 映射 + 实测就能推进"
        });
    }

    [McpServerTool(Name = "compat_pack", Idempotent = false),
     Description("生成升级副本：把声明只到旧版本的模组复制一份到 <root>\\_Compat\\<ver>\\，改写副本的 About（补 supportedVersions、名字加 [MICVCHAN 1.7] 前缀，packageId 保持不变）并生成 LoadFolders.xml 做版本目录映射。原模组目录一个字节都不动。默认只处理纯 XML 模组，含 DLL 的需显式 includeDllClean=true。必须传 confirm=true。")]
    public static string CompatPack_(
        [Description("目标游戏版本，默认 1.7")] string version = "1.7",
        [Description("扫描源：workshop / 目录路径 / catalog；多个目录用 ; 分隔")] string source = "workshop",
        [Description("只处理这些 packageId，逗号分隔；不传则按分级自动挑")] string? packages = null,
        [Description("把含 DLL 的模组也复制进来（只在审计确认 dll_clean 时才建议开）")] bool includeDllClean = false,
        [Description("单个模组体积上限，单位 MB，默认 300")] int maxMb = 300,
        [Description("目标已存在时是否覆盖，默认 false")] bool overwrite = false,
        [Description("必须显式传 true 才执行写操作")] bool confirm = false,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        if (!confirm)
            return Json(new
            {
                error = "confirmation_required",
                message = "会在 <root>\\_Compat\\<ver>\\ 下生成副本（不改原模组）。确认请传 confirm=true；先跑 compat_plan 看会处理哪些。"
            });

        var r = Root(root);
        var src = string.IsNullOrWhiteSpace(source) ? "workshop" : source.Trim();
        var mods = ResolveSource(src, r, version);

        if (!string.IsNullOrWhiteSpace(packages))
        {
            var want = packages!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            mods = mods.Where(m => want.Contains(m.PackageId)).ToList();
        }

        var (made, skipped) = CompatPack.Run(mods, r, version, includeDllClean, maxMb * 1024L * 1024L, overwrite);

        return Json(new
        {
            version,
            source = src,
            staging = CompatPack.StagingDir(r, version),
            madeCount = made.Count,
            skippedCount = skipped.Count,
            totalMb = made.Sum(x => x.Bytes) / 1024 / 1024,
            made = made.Select(x => new
            {
                x.PackageId,
                x.Name,
                x.Target,
                x.ContentDir,
                x.Note,
                sizeMb = x.Bytes / 1024 / 1024,
                x.LoadFolders,
                x.ShadowedBy,
                shadowWarning = string.IsNullOrEmpty(x.ShadowedBy)
                    ? null
                    : $"这个模组在 {version}\\Mods 下已经有生效副本 {x.ShadowedBy}。游戏加载的是那一份，改工坊原目录不会生效；本次副本装进去还会 duplicate_package_id。要修就去修那一份。"
            }).ToArray(),
            skipped = skipped.Take(30).ToArray(),
            next = "副本在 _Compat 下，不会自动进游戏。确认无误后把需要的目录复制进 <root>\\<ver>\\Mods\\，并在模组列表里勾选；同一 packageId 的原模组不要再启用，否则会 duplicate_package_id。"
        });
    }

    [McpServerTool(Name = "save_upgrade", Idempotent = false),
     Description("旧存档迁移：把旧版本存档改成能在目标版本引擎 + 改名后的模组集下载入。做三件事——改 gameVersion、把 modIds 里的老 packageId 重绑到本机同源新 id、写回后回读校验。默认只出计划（dry run），传 confirm=true 才落盘，且落盘前自动备份为 .bak-before-upgrade。")]
    public static string SaveUpgrade_(
        [Description("存档 .rws 完整路径；传 latest 则取目标版本 Saves 目录里最新的一个")] string path,
        [Description("目标游戏版本，默认 1.7")] string version = "1.7",
        [Description("写入存档的 gameVersion 值；不传则取目标版本 ModsConfig 里的 version")] string? gameVersion = null,
        [Description("手工映射，格式 old=new,old2=new2；自动同源改名失败时用")] string? map = null,
        [Description("必须显式传 true 才真正写盘")] bool confirm = false,
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        var ver = string.IsNullOrWhiteSpace(version) ? "1.7" : version.Trim();

        var target = path?.Trim() ?? "";
        if (target.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.Combine(LoadoutCatalog.GameDataDir(r, ver), "Saves");
            if (!Directory.Exists(dir)) return Json(new { error = "saves_not_found", dir });
            var f = new DirectoryInfo(dir).GetFiles("*.rws").OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
            if (f == null) return Json(new { error = "no_save_file", dir });
            target = f.FullName;
        }
        else if (!string.IsNullOrWhiteSpace(target) && !target.Contains('\\') && !target.Contains('/'))
        {
            target = Path.Combine(LoadoutCatalog.GameDataDir(r, ver), "Saves", target.EndsWith(".rws") ? target : target + ".rws");
        }

        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
            return Json(new { error = "save_not_found", path = target });

        var cat = LoadoutCatalog.Build(r, ver);
        var gv = string.IsNullOrWhiteSpace(gameVersion) ? cat.ModsConfigVersion : gameVersion!.Trim();

        var manual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(map))
            foreach (var pair in map!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var i = pair.IndexOf('=');
                if (i > 0) manual[pair[..i].Trim()] = pair[(i + 1)..].Trim();
            }

        var plan = SaveUpgrade.BuildPlan(target, gv, cat, manual);

        string? backup = null;
        string? verify = null;
        if (confirm)
            (backup, verify) = SaveUpgrade.Commit(target, plan);

        return Json(new
        {
            file = target,
            sizeMb = Math.Round(plan.SizeBytes / 1024.0 / 1024.0, 2),
            compressed = plan.Compressed,
            gameVersion = new { from = plan.OriginalGameVersion, to = plan.TargetGameVersion },
            modCount = plan.ModCount,
            remapCount = plan.Remaps.Count,
            remaps = plan.Remaps.Take(50).Select(x => new { from = x.Old, to = x.New, why = x.Why }).ToArray(),
            unresolvedCount = plan.Unresolved.Count,
            unresolved = plan.Unresolved.Take(50).ToArray(),
            written = confirm,
            backup,
            verify,
            next = confirm
                ? "存档已改。先在 1.7 里试载入；若报缺 Def，用 missing_defs 生成的占位 Def 兜底（下一步能力）。"
                : "这是 dry run，一个字节都没写。确认清单无误再传 confirm=true。unresolved 里的 id 本机没有同源模组，需手工 map 或补装模组。"
        });
    }

    private static List<ModMeta> ResolveSource(string src, string root, string version)
    {
        if (src.Equals("catalog", StringComparison.OrdinalIgnoreCase))
            return LoadoutCatalog.Build(root, version).Mods.ToList();

        if (src.Equals("workshop", StringComparison.OrdinalIgnoreCase))
            return WorkshopIndex.Get(root).Mods.Select(w => LoadoutCatalog.ReadMeta(w.Dir, version)).ToList();

        var mods = new List<ModMeta>();
        foreach (var d in src.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Directory.Exists(d)) continue;
            foreach (var sub in Directory.EnumerateDirectories(d))
            {
                var hasAbout = File.Exists(Path.Combine(sub, "About", "About.xml")) ||
                               File.Exists(Path.Combine(sub, "About.xml"));
                if (!hasAbout) continue;
                mods.Add(LoadoutCatalog.ReadMeta(sub, version));
            }
        }
        return mods;
    }

    private static string NormalizeDirKey(string dir)
    {
        try { return Path.GetFullPath(dir).TrimEnd('\\').ToLowerInvariant(); }
        catch { return (dir ?? "").TrimEnd('\\').ToLowerInvariant(); }
    }

    private static string Tail(string s, int lines)
    {
        var arr = s.Split('\n').Where(l => l.Trim().Length > 0).ToArray();
        return string.Join("\n", arr.Skip(Math.Max(0, arr.Length - lines)));
    }

    // ---------------- 存档编码 ----------------

    /// <summary>只看文件头，不解压。压缩类的判定要便宜、要能对任何 .rws 用。</summary>
    private static (string Kind, string Detail) ProbeEncoding(string path)
    {
        using var fs = File.OpenRead(path);
        var b = new byte[4];
        var n = fs.Read(b, 0, 4);
        if (n >= 4 && b[0] == 0x28 && b[1] == 0xB5 && b[2] == 0x2F && b[3] == 0xFD)
            return ("zstd", "zstd 帧（魔数 28 B5 2F FD）");
        if (n >= 2 && b[0] == 0x1F && b[1] == 0x8B)
            return ("gzip", "gzip（魔数 1F 8B）");
        if (n >= 2 && b[0] == 0x50 && b[1] == 0x4B)
            return ("zip", "zip 容器（魔数 50 4B）");
        if (n >= 1 && b[0] == (byte)'<')
            return ("xml", "明文 XML");
        return ("unknown", "未知编码");
    }

    private static string? LatestSave(string r, string version)
    {
        var savesDir = Path.Combine(LoadoutCatalog.GameDataDir(r, version), "Saves");
        if (!Directory.Exists(savesDir)) return null;
        return new DirectoryInfo(savesDir).GetFiles("*.rws")
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    [McpServerTool(Name = "save_format", ReadOnly = true, Idempotent = true),
     Description("判定一份 .rws 存档的编码方式（zstd / gzip / zip / 明文 XML），列出本机已启用、看起来在压缩存档的模组，并说明「发给没装那个模组的人会怎样」。只读文件头，不解压、不写文件。想知道对方为什么打不开这份存档，先跑这个。")]
    public static string SaveFormat(
        [Description("存档绝对路径，.rws；不传则取该版本 Saves 目录最新一份")] string? path = null,
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        path ??= LatestSave(r, version);
        if (string.IsNullOrWhiteSpace(path)) return Json(new { error = "no_save_found" });
        if (!File.Exists(path)) return Json(new { error = "file_not_found", path });

        var (kind, detail) = ProbeEncoding(path);
        var fi = new FileInfo(path);

        var suspects = new List<object>();
        try
        {
            foreach (var m in LoadoutCatalog.Build(r, version).Mods.Where(m => m.Active))
            {
                var hay = ((m.PackageId ?? "") + " " + (m.Name ?? "")).ToLowerInvariant();
                if (hay.Contains("compress") || hay.Contains("压缩") || hay.Contains("壓縮"))
                    suspects.Add(ModDto(m));
            }
        }
        catch { /* 目录解析失败不该挡住编码判定 */ }

        var effect = kind switch
        {
            "xml" => "明文 XML：任何 RimWorld 都能直接读，直接发就行。",
            "zstd" => "zstd 压缩：写出它的那个模组不在场，对方打开会失败，而不是显示成乱码。",
            "gzip" => "gzip 压缩：同上，需要对应模组才能读。",
            "zip" => "zip 容器：不是 .rws 的正常形态，需要先解出里面的 .rws。",
            _ => "编码无法识别，可能被别的工具处理过。"
        };

        return Json(new
        {
            ok = true,
            path,
            bytes = fi.Length,
            modified = fi.LastWriteTime,
            encoding = kind,
            encodingDetail = detail,
            readableByVanilla = kind == "xml",
            compressedBy = suspects.Count > 0 ? suspects : null,
            effect,
            fix = kind == "xml" ? null : "要发给没装压缩模组的人：调 save_plain 导出明文副本，把那个文件发过去。"
        });
    }

    [McpServerTool(Name = "save_plain", ReadOnly = false),
     Description("把压缩过的 .rws 解出成明文 XML 副本，专为「我有压缩存档模组、对方没有」这种情况。原存档一字不动；输出到 _State\\plain\\，同名已存在就加时间戳。写完回读首字节确认真的是明文，返回新路径。")]
    public static string SavePlain(
        [Description("存档绝对路径，.rws；不传则取该版本 Saves 目录最新一份")] string? path = null,
        [Description("输出目录；不传则写到 <root>\\_State\\plain")] string? outDir = null,
        [Description("游戏版本，默认 1.7")] string version = "1.7",
        [Description("项目根目录；不传则按 RIMWORLD_ROOT 或自动探测解析")] string? root = null)
    {
        var r = Root(root);
        path ??= LatestSave(r, version);
        if (string.IsNullOrWhiteSpace(path)) return Json(new { error = "no_save_found" });
        if (!File.Exists(path)) return Json(new { error = "file_not_found", path });

        var (kind, _) = ProbeEncoding(path);
        if (kind == "zip")
            return Json(new
            {
                error = "unsupported_container",
                path,
                message = "zip 容器不在处理范围：先解压出里面的 .rws，再对这个文件调一次。"
            });

        var dir = string.IsNullOrWhiteSpace(outDir) ? Path.Combine(r, "_State", "plain") : outDir!;
        Directory.CreateDirectory(dir);

        var stem = Path.GetFileNameWithoutExtension(path);
        var target = Path.Combine(dir, stem + ".plain.rws");
        if (File.Exists(target))
            target = Path.Combine(dir, stem + "." + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".plain.rws");

        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Stream reader = input;
            if (kind == "zstd") reader = new ZstdSharp.DecompressionStream(input);
            else if (kind == "gzip") reader = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);

            using (var output = File.Create(target))
                reader.CopyTo(output);

            // 回读：明文 .rws 可能是 '<' 开头，也可能带 UTF-8 BOM（EF BB BF）
            string verify;
            using (var check = File.OpenRead(target))
            {
                var head = new byte[4];
                var n = check.Read(head, 0, 4);
                var i = (n >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) ? 3 : 0;
                verify = n > i && head[i] == '<'
                    ? (i > 0 ? "通过：明文 XML（带 UTF-8 BOM）" : "通过：明文 XML")
                    : $"异常：首个有效字节是 0x{(n > i ? head[i] : 0):X2}，不是明文 XML";
            }

            return Json(new
            {
                ok = verify.StartsWith("通过", StringComparison.Ordinal),
                source = path,
                output = target,
                encoding = kind,
                sourceBytes = new FileInfo(path).Length,
                outputBytes = new FileInfo(target).Length,
                verify,
                note = "这份是明文存档，发给没装压缩模组的人可以直接载入。原存档没有改动。"
            });
        }
        catch (Exception ex)
        {
            return Json(new { error = "decompress_failed", path, message = ex.Message });
        }
    }
    // ── 互操作：谁该管哪件事 ─────────────────────────────────────────────
    // 机器上装了更齐全的同类 MCP 时，不是「两个都能用」就不管，而是把重复的工具从 tools/list 里摘掉，
    // 免得 agent 在同一件事上看到两套口径、也免得两个写入口来回覆盖同一份 ModsConfig。

    [McpServerTool(Name = "interop_status", ReadOnly = true, Idempotent = true),
     Description("看本服务与其它 RimWorld MCP 的能力分工：按「加载顺序排序 / 排序审计 / 存档兼容 / packageId 顶替 / 日志归因 / Def 检索 / Patch 求值 / C# API / 模组构建 / 开发脚手架 / XML 补丁生成 / 贴图占位 / 运行期控制」十三项列出各自负责的工具，以及哪些工具已按 _State\\mcp-interop.json 让位给别人（被让位的工具不会出现在 tools/list 里）。回答「这个活该用哪个 MCP」时先看这个。")]
    public static string InteropStatus()
    {
        var shadows = McpInterop.Shadows();
        return Json(new
        {
            configPath = McpInterop.ConfigPath,
            shadowCount = shadows.Count,
            shadows,
            capabilities = McpInterop.CapabilityMatrix(),
            note = shadows.Count == 0
                ? "当前没有让位的工具：本服务全部工具可见。装好邻居 MCP 后，用 set_interop 指定让位关系。"
                : "被让位的工具已从 tools/list 移除；想拿回来调 set_interop(unshadow=...)。"
        });
    }

    [McpServerTool(Name = "set_interop"),
     Description("登记「哪个工具让位给哪个 MCP」。shadow 传工具名（逗号分隔，如 sort_plan,sort_apply），by 写提供方（如 ToumanLin/RimArcho），reason 写为什么它更合适；unshadow 传工具名表示恢复。写入 _State\\mcp-interop.json，下次 tools/list 生效（同进程内也立即生效）。必须传 confirm=true。")]
    public static string SetInterop(
        [Description("确认写入。不传直接拒绝。")] bool confirm = false,
        [Description("要让位的工具名，逗号分隔，如 sort_plan,sort_apply")] string? shadow = null,
        [Description("提供方标识，如 ToumanLin/RimArcho")] string? by = null,
        [Description("为什么由它接管；会存进配置文件，给人看的")] string? reason = null,
        [Description("要恢复的工具名，逗号分隔")] string? unshadow = null)
    {
        if (!confirm)
            return Json(new { error = "confirm_required", message = "写 interop 配置会影响工具可见性。确认要改请传 confirm=true。" });

        var list = McpInterop.Shadows().ToList();
        var added = new List<string>();
        var removed = new List<string>();

        if (!string.IsNullOrWhiteSpace(shadow))
        {
            if (string.IsNullOrWhiteSpace(by))
                return Json(new { error = "by_required", message = "让位必须写 by（谁接管），否则以后看不出为什么这个工具不见了。" });
            foreach (var raw in shadow!.Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var tool = raw.Trim();
                list.RemoveAll(s => string.Equals(s.Tool, tool, StringComparison.OrdinalIgnoreCase));
                list.Add(new McpInterop.ShadowEntry { Tool = tool, By = by.Trim(), Reason = reason?.Trim() ?? "" });
                added.Add(tool);
            }
        }

        if (!string.IsNullOrWhiteSpace(unshadow))
            foreach (var raw in unshadow!.Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var tool = raw.Trim();
                var n = list.RemoveAll(s => string.Equals(s.Tool, tool, StringComparison.OrdinalIgnoreCase));
                if (n > 0) removed.Add(tool);
            }

        McpInterop.Write(list);
        return Json(new
        {
            ok = true,
            path = McpInterop.ConfigPath,
            added,
            removed,
            shadowCount = McpInterop.Shadows().Count,
            note = "改动对下一次 tools/list 生效；本进程内已立即生效（每个工具列表请求都会重新读配置）。"
        });
    }
}

