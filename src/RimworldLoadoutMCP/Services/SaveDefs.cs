using System.Text.RegularExpressions;

namespace RimworldLoadoutServer.Services;

public sealed class SaveDefEntry
{
    public string DefName { get; set; } = "";
    public int Count { get; set; }
    /// <summary>在哪个未启用的模组里找到了定义；空串表示哪都没找到。</summary>
    public string Owner { get; set; } = "";
    public string OwnerPackageId { get; set; } = "";
}

/// <summary>
/// 存档里的 Def 引用对账：把 .rws 里每一处 &lt;def&gt;X&lt;/def&gt; 拿去和「当前启用模组的
/// Defs + Patches 里出现过的 defName」比，缺的那些再回头找是不是落在某个没启用的模组里。
/// 只读：不改存档、不加载游戏程序集。
/// </summary>
public static class SaveDefs
{
    private static readonly Regex DefRef = new(@"<def>([^<]{1,120})</def>", RegexOptions.Compiled);
    private static readonly Regex DefName = new(@"<defName>\s*([^<\s]{1,120})\s*</defName>", RegexOptions.Compiled);
    private static readonly Regex ModIdsBlock = new(@"<modIds>([\s\S]*?)</modIds>", RegexOptions.Compiled);
    private static readonly Regex LiItem = new(@"<li>([^<]{1,200})</li>", RegexOptions.Compiled);

    public static string ReadText(string path) => SaveUpgrade.Read(path).Text;

    public static List<string> SaveModIds(string text)
    {
        var ids = new List<string>();
        foreach (Match m in ModIdsBlock.Matches(text))
            foreach (Match li in LiItem.Matches(m.Groups[1].Value))
            {
                var v = li.Groups[1].Value.Trim();
                if (v.Length > 0) ids.Add(v);
            }
        return ids;
    }

    /// <summary>统计存档里每一处 Def 引用出现的次数（保持首次出现顺序）。</summary>
    public static List<SaveDefEntry> References(string text)
    {
        var order = new List<SaveDefEntry>();
        var index = new Dictionary<string, SaveDefEntry>(StringComparer.Ordinal);
        foreach (Match m in DefRef.Matches(text))
        {
            var name = m.Groups[1].Value.Trim();
            if (name.Length == 0 || name.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
            if (!index.TryGetValue(name, out var e))
            {
                e = new SaveDefEntry { DefName = name };
                index[name] = e;
                order.Add(e);
            }
            e.Count++;
        }
        return order;
    }

    /// <summary>
    /// 收集「当前这套配置下存在」的 defName：Core、各 DLC、所有启用模组的 Defs 与 Patches。
    /// Patches 也扫，因为 PatchOperationAdd 能在运行时造出新 defName。
    /// </summary>
    public static (HashSet<string> Defs, int Files) Inventory(string root, string version, LoadoutCatalog cat)
    {
        var defs = new HashSet<string>(StringComparer.Ordinal);
        var dirs = new List<string>();

        var data = Path.Combine(root, version, "Data");
        if (Directory.Exists(data))
            foreach (var d in Directory.GetDirectories(data)) dirs.Add(d);
        foreach (var m in cat.Mods)
            if (m.Active && Directory.Exists(m.Dir)) dirs.Add(m.Dir);

        // 工坊副本不在 catalog 里（catalog 只扫 <root>\<ver>\Mods）。启用的工坊模组同样会提供 def，
        // 漏掉它们会让存档里一半的 def 被算成「已安装模组里都找不到」。
        var activeIds = new HashSet<string>(cat.ActiveIds, StringComparer.OrdinalIgnoreCase);
        foreach (var w in WorkshopIndex.Get(root).Mods)
            if (activeIds.Contains(w.PackageId) && Directory.Exists(w.Dir)) dirs.Add(w.Dir);

        var files = new List<string>();
        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.xml", SearchOption.AllDirectories))
                {
                    // 模组常把内容放在版本子目录（<mod>\1.6\Defs\...），所以按路径段判断而不是只看根下 Defs。
                    var norm = "\\" + f.Replace('/', '\\');
                    if (norm.Contains("\\Defs\\", StringComparison.OrdinalIgnoreCase)
                        || norm.Contains("\\Patches\\", StringComparison.OrdinalIgnoreCase))
                        files.Add(f);
                }
            }
            catch { }
        }

        var bag = new HashSet<string>(StringComparer.Ordinal);
        var gate = new object();
        Parallel.ForEach(files, f =>
        {
            try
            {
                var text = File.ReadAllText(f);
                if (!text.Contains("<defName>", StringComparison.Ordinal)) return;
                var local = new HashSet<string>(StringComparer.Ordinal);
                foreach (Match m in DefName.Matches(text)) local.Add(m.Groups[1].Value);
                if (local.Count == 0) return;
                lock (gate) foreach (var n in local) bag.Add(n);
            }
            catch { }
        });

        return (bag, files.Count);
    }

    /// <summary>
    /// 给一批模组建 defName → 模组的索引，用来回答「这个 def 到底在哪个模组里」。
    /// 只在有缺失项时对未启用模组调用一次，比逐个名字满盘搜便宜得多。
    /// </summary>
    public static Dictionary<string, ModMeta> Index(IEnumerable<ModMeta> mods)
    {
        var map = new Dictionary<string, ModMeta>(StringComparer.Ordinal);
        var files = new List<(string File, ModMeta Mod)>();
        foreach (var m in mods)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(m.Dir, "*.xml", SearchOption.AllDirectories))
                {
                    var norm = "\\" + f.Replace('/', '\\');
                    if (norm.Contains("\\Defs\\", StringComparison.OrdinalIgnoreCase)
                        || norm.Contains("\\Patches\\", StringComparison.OrdinalIgnoreCase))
                        files.Add((f, m));
                }
            }
            catch { }
        }

        var gate = new object();
        Parallel.ForEach(files, item =>
        {
            try
            {
                var t = File.ReadAllText(item.File);
                if (!t.Contains("<defName>", StringComparison.Ordinal)) return;
                var local = new HashSet<string>(StringComparer.Ordinal);
                foreach (Match m in DefName.Matches(t)) local.Add(m.Groups[1].Value);
                lock (gate)
                    foreach (var n in local)
                        map.TryAdd(n, item.Mod);
            }
            catch { }
        });

        return map;
    }
}
