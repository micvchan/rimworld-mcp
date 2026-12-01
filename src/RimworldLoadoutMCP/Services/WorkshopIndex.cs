using System.Text.Json;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 工坊副本索引：RimWorld 实际会从 steammapps/workshop/content/294100/&lt;id&gt; 直接加载模组，
/// 只存在工坊、没复制进 &lt;root&gt;\&lt;ver&gt;\Mods 的模组一样是"已安装"。
/// 原先 LoadoutCatalog 只扫 Mods 目录，导致这类模组被 check_save 误判成 notInstalled。
/// </summary>
public sealed class WorkshopEntry
{
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Dir { get; set; } = "";
    public List<string> SupportedVersions { get; set; } = new();
}

internal sealed class WorkshopCache
{
    public string Signature { get; set; } = "";
    public string ContentDir { get; set; } = "";
    public List<WorkshopEntry> Mods { get; set; } = new();
}

public sealed class WorkshopIndex
{
    private static readonly Dictionary<string, WorkshopIndex> Shared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public string ContentDir { get; private set; } = "";
    public bool Found => !string.IsNullOrEmpty(ContentDir);
    public string? Error { get; private set; }
    public List<WorkshopEntry> Mods { get; } = new();
    public long BuildMs { get; private set; }
    public bool FromCache { get; private set; }

    public WorkshopEntry? ByPackage(string pkg) =>
        Mods.FirstOrDefault(m => string.Equals(m.PackageId, pkg, StringComparison.OrdinalIgnoreCase));

    public static string CachePath(string root) =>
        Path.Combine(LoadoutCatalog.StateDir(root), "workshop_index.json");

    public static WorkshopIndex Get(string root, bool force = false)
    {
        var key = Path.GetFullPath(root).TrimEnd('\\');
        if (!force)
        {
            lock (Gate)
                if (Shared.TryGetValue(key, out var hit)) return hit;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var idx = new WorkshopIndex();

        idx.ContentDir = Locate(root) ?? "";
        if (!idx.Found)
        {
            idx.Error = "workshop_dir_not_found";
            idx.BuildMs = sw.ElapsedMilliseconds;
            lock (Gate) Shared[key] = idx;
            return idx;
        }

        var sig = Signature(idx.ContentDir);
        if (!force)
        {
            try
            {
                var cachePath = CachePath(root);
                if (File.Exists(cachePath))
                {
                    var c = JsonSerializer.Deserialize<WorkshopCache>(File.ReadAllText(cachePath));
                    if (c != null && c.Signature == sig && c.ContentDir == idx.ContentDir)
                    {
                        idx.Mods.AddRange(c.Mods);
                        idx.FromCache = true;
                    }
                }
            }
            catch { }
        }

        if (!idx.FromCache)
        {
            try
            {
                foreach (var d in Directory.EnumerateDirectories(idx.ContentDir))
                {
                    var hasAbout = File.Exists(Path.Combine(d, "About", "About.xml")) ||
                                   File.Exists(Path.Combine(d, "About.xml"));
                    if (!hasAbout) continue;
                    var meta = LoadoutCatalog.ReadMeta(d, "");
                    if (!meta.HasPackageId) continue;
                    idx.Mods.Add(new WorkshopEntry
                    {
                        PackageId = meta.PackageId,
                        Name = meta.Name,
                        Folder = Path.GetFileName(d),
                        Dir = d,
                        SupportedVersions = meta.SupportedVersions
                    });
                }
            }
            catch (Exception e) { idx.Error = e.Message; }

            try
            {
                Directory.CreateDirectory(LoadoutCatalog.StateDir(root));
                File.WriteAllText(CachePath(root), JsonSerializer.Serialize(new WorkshopCache
                {
                    Signature = sig,
                    ContentDir = idx.ContentDir,
                    Mods = idx.Mods
                }));
            }
            catch { }
        }

        idx.BuildMs = sw.ElapsedMilliseconds;
        lock (Gate) Shared[key] = idx;
        return idx;
    }

    private static string Signature(string dir)
    {
        try
        {
            var dirs = Directory.EnumerateDirectories(dir).ToList();
            var newest = dirs.Select(d =>
            {
                try { return new DirectoryInfo(d).LastWriteTimeUtc.Ticks; } catch { return 0L; }
            }).DefaultIfEmpty(0L).Max();
            return $"{dirs.Count}:{newest}";
        }
        catch { return "0:0"; }
    }

    /// <summary>按 环境变量 → _State\workshop_dir.txt → 各盘符常见 Steam 布局 的顺序定位工坊 content 目录。</summary>
    private static string? Locate(string root)
    {
        var candidates = new List<string>();

        var env = Environment.GetEnvironmentVariable("RIMWORLD_WORKSHOP_DIR");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env.Trim());

        try
        {
            var marker = Path.Combine(root, "_State", "workshop_dir.txt");
            if (File.Exists(marker))
            {
                var line = File.ReadAllText(marker).Trim();
                if (line.Length > 0) candidates.Add(line);
            }
        }
        catch { }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                foreach (var b in new[] { "Steam", "SteamLibrary", "SteamGames", "Games\\Steam",
                                          @"Program Files (x86)\Steam", @"Program Files\Steam" })
                    candidates.Add(Path.Combine(drive.Name, b, "steamapps", "workshop", "content", "294100"));
            }
        }
        catch { }

        foreach (var c in candidates)
        {
            try { if (Directory.Exists(c)) return c; } catch { }
        }
        return null;
    }
}
