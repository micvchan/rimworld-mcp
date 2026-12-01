using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 把「只声明到旧版本」的模组做成可在目标版本加载的升级副本。
/// 原则：绝不改动原模组目录一个字节——全部复制到 &lt;root&gt;\_Compat\&lt;ver&gt;\ 下再改副本，
/// 原模组随时可以对照/回退。packageId 保持原样，这样旧存档的 modIds 还能对上。
/// </summary>
public static class CompatPack
{
    public sealed class Made
    {
        public string PackageId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
        public string ContentDir { get; set; } = "";
        public string LoadFolders { get; set; } = "";
        public long Bytes { get; set; }
        public string Note { get; set; } = "";
        /// <summary>目标版本 Mods 里已经存在的同 packageId 目录。非空说明游戏加载的是那一份，
        /// 我们新生成的副本装进去反而会 duplicate_package_id，要修就得修这一份。</summary>
        public string ShadowedBy { get; set; } = "";
    }

    public sealed class Skipped
    {
        public string PackageId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    public static string StagingDir(string root, string version) =>
        Path.Combine(root, "_Compat", version);

    /// <summary>
    /// 找出目标版本 mods 目录里"实际会被加载"的同 packageId 目录。
    /// 关键教训：工坊目录不一定生效——RimPort.ps1 之类的移植工具会在 &lt;root&gt;\&lt;ver&gt;\Mods 下留一份 P_ 副本，
    /// 那份才是游戏真正加载的。改错地方等于白改。
    /// </summary>
    public static string FindInstalledCopy(string root, string version, string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return "";
        var modsDir = Path.Combine(root, version, "Mods");
        if (!Directory.Exists(modsDir)) return "";
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(modsDir))
            {
                var about = Path.Combine(dir, "About", "About.xml");
                if (!File.Exists(about)) continue;
                string text;
                try { text = File.ReadAllText(about); }
                catch { continue; }
                var m = Regex.Match(text, @"<packageId>\s*([^<\s]+)\s*</packageId>", RegexOptions.IgnoreCase);
                if (m.Success && m.Groups[1].Value.Trim().Equals(packageId, StringComparison.OrdinalIgnoreCase))
                    return dir;
            }
        }
        catch { }
        return "";
    }

    /// <summary>按版本号从大到小挑一个"最接近目标版本"的内容目录；根目录用 "/" 表示。</summary>
    public static string PickContentDir(string modDir, string version)
    {
        try
        {
            var versioned = Directory.EnumerateDirectories(modDir)
                .Select(d => (dir: d, name: Path.GetFileName(d)))
                .Where(x => Regex.IsMatch(x.name, @"^\d+\.\d+$"))
                .ToList();

            if (versioned.Count == 0) return "/";

            // 有和目标版本同名的目录，直接用
            var exact = versioned.FirstOrDefault(x => x.name == version);
            if (exact.dir != null) return exact.name;

            // 否则取小于等于目标版本里最大的那个
            var target = ParseVer(version);
            var best = versioned
                .Select(x => (x.dir, x.name, v: ParseVer(x.name)))
                .Where(x => x.v.HasValue && target.HasValue && Compare(x.v.Value, target.Value) <= 0)
                .OrderByDescending(x => x.v)
                .FirstOrDefault();

            return best.dir == null ? "/" : best.name;
        }
        catch { return "/"; }
    }

    private static (int, int)? ParseVer(string s)
    {
        var m = Regex.Match(s, @"^(\d+)\.(\d+)$");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    private static int Compare((int, int) a, (int, int) b) =>
        a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2);

    public static string SafeFolder(string folder)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder("MICVCHAN_UP_");
        foreach (var c in folder)
            sb.Append(Array.IndexOf(bad, c) >= 0 || c == ' ' ? '_' : c);
        var s = sb.ToString();
        return s.Length > 80 ? s.Substring(0, 80) : s;
    }

    public static string BuildAboutXml(string originalAboutXml, ModMeta meta, string version)
    {
        var xml = originalAboutXml;
        var versions = $"<supportedVersions>\n    <li>{version}</li>\n  </supportedVersions>";

        if (Regex.IsMatch(xml, @"<supportedVersions>[\s\S]*?</supportedVersions>"))
            xml = Regex.Replace(xml, @"<supportedVersions>[\s\S]*?</supportedVersions>", versions);
        else if (Regex.IsMatch(xml, @"<packageId>[^<]*</packageId>"))
            xml = Regex.Replace(xml, @"(<packageId>[^<]*</packageId>)", "$1\n  " + versions);
        else
            xml = xml.Replace("</ModMetaData>", "  " + versions + "\n</ModMetaData>");

        // 名字加前缀，方便在模组列表里一眼认出这是兼容副本
        if (!meta.Name.StartsWith("[MICVCHAN 1.7]", StringComparison.OrdinalIgnoreCase))
        {
            var tagged = "[MICVCHAN 1.7] " + meta.Name;
            if (Regex.IsMatch(xml, @"<name>[\s\S]*?</name>"))
                xml = Regex.Replace(xml, @"<name>[\s\S]*?</name>", $"<name>{tagged}</name>", RegexOptions.None, TimeSpan.FromSeconds(2));
            else
                xml = xml.Replace("</packageId>", $"</packageId>\n  <name>{tagged}</name>");
        }
        return xml;
    }

    public static string BuildLoadFolders(string contentDir, string version)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<loadFolders>");
        sb.AppendLine($"  <v{version}>");
        sb.AppendLine("    <li>/</li>");
        if (contentDir != "/" && contentDir.Length > 0)
            sb.AppendLine($"    <li>{contentDir}</li>");
        sb.AppendLine($"  </v{version}>");
        sb.AppendLine("</loadFolders>");
        return sb.ToString();
    }

    /// <summary>递归复制，返回总字节数；跳过 About（会单独重写）和常见无用目录。</summary>
    public static long CopyTree(string from, string to, string skipRel)
    {
        long bytes = 0;
        Directory.CreateDirectory(to);

        foreach (var file in Directory.EnumerateFiles(from))
        {
            var rel = Path.GetFileName(file);
            if (string.Equals(rel, "About.xml", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) continue;
            var dst = Path.Combine(to, rel);
            File.Copy(file, dst, true);
            bytes += new FileInfo(dst).Length;
        }

        foreach (var dir in Directory.EnumerateDirectories(from))
        {
            var name = Path.GetFileName(dir);
            if (name.Equals("About", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.StartsWith(".", StringComparison.Ordinal)) continue;
            if (name.Equals("_Compat", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("bin", StringComparison.OrdinalIgnoreCase)) continue;
            bytes += CopyTree(dir, Path.Combine(to, name), Path.Combine(skipRel, name));
        }
        return bytes;
    }

    public static (List<Made> made, List<Skipped> skipped) Run(
        IEnumerable<ModMeta> mods, string root, string version,
        bool includeDllClean, long maxBytes, bool overwrite)
    {
        var made = new List<Made>();
        var skipped = new List<Skipped>();
        var staging = StagingDir(root, version);
        Directory.CreateDirectory(staging);

        foreach (var m in mods)
        {
            var grade = Classify(m, root, version);
            if (grade is not ("xml_only" or "xml_versioned" or "ready_for_copy"))
            {
                skipped.Add(new Skipped
                {
                    PackageId = m.PackageId,
                    Name = m.Name,
                    Reason = grade switch
                    {
                        "has_dll" => "有 DLL，" + (includeDllClean ? "但未通过审计" : "默认不复制（用 includeDllClean 慎重开启）"),
                        "declares_target" => $"About 已经声明支持 {version}，不需要副本",
                        "no_about" => "没有 About.xml，不是正式模组",
                        "no_target_dir" => $"既无 {version} 目录也无旧版目录，没有可映射的内容",
                        _ => grade
                    }
                });
                continue;
            }

            var hasDll = HasDll(m.Dir);
            if (hasDll && !includeDllClean)
            {
                skipped.Add(new Skipped { PackageId = m.PackageId, Name = m.Name, Reason = "含 DLL，默认不复制" });
                continue;
            }

            var target = Path.Combine(staging, SafeFolder(m.Folder));
            if (Directory.Exists(target) && !overwrite)
            {
                skipped.Add(new Skipped { PackageId = m.PackageId, Name = m.Name, Reason = "目标已存在（overwrite=false）" });
                continue;
            }
            try { if (Directory.Exists(target)) Directory.Delete(target, true); } catch { }

            try
            {
                var contentDir = PickContentDir(m.Dir, version);
                var bytes = CopyTree(m.Dir, target, "");

                if (bytes > maxBytes)
                {
                    try { Directory.Delete(target, true); } catch { }
                    skipped.Add(new Skipped
                    {
                        PackageId = m.PackageId,
                        Name = m.Name,
                        Reason = $"体积 {bytes / 1024 / 1024} MB 超过上限 {maxBytes / 1024 / 1024} MB"
                    });
                    continue;
                }

                var aboutPath = Path.Combine(m.Dir, "About", "About.xml");
                var about = File.Exists(aboutPath) ? File.ReadAllText(aboutPath) : "";
                Directory.CreateDirectory(Path.Combine(target, "About"));
                File.WriteAllText(Path.Combine(target, "About", "About.xml"),
                    BuildAboutXml(about, m, version), new UTF8Encoding(false));

                var lf = BuildLoadFolders(contentDir, version);
                File.WriteAllText(Path.Combine(target, "LoadFolders.xml"), lf, new UTF8Encoding(false));

                made.Add(new Made
                {
                    PackageId = m.PackageId,
                    Name = m.Name,
                    Source = m.Dir,
                    Target = target,
                    ContentDir = contentDir,
                    LoadFolders = lf.Trim(),
                    Bytes = bytes,
                    Note = contentDir == "/" ? "内容在根目录，直接映射" : $"内容映射到 {contentDir}/",
                    ShadowedBy = FindInstalledCopy(root, version, m.PackageId)
                });
            }
            catch (Exception e)
            {
                skipped.Add(new Skipped { PackageId = m.PackageId, Name = m.Name, Reason = "复制失败：" + e.Message });
            }
        }

        return (made, skipped);
    }

    private static bool HasDll(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories).Any(f =>
            {
                var n = Path.GetFileName(f);
                return !n.Equals("0Harmony.dll", StringComparison.OrdinalIgnoreCase)
                       && !n.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                       && !n.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
                       && !n.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase);
            });
        }
        catch { return false; }
    }

    private static string Classify(ModMeta m, string root, string version)
    {
        if (!File.Exists(Path.Combine(m.Dir, "About", "About.xml")) &&
            !File.Exists(Path.Combine(m.Dir, "About.xml")))
            return "no_about";

        if (m.SupportedVersions.Contains(version)) return "declares_target";

        var hasTargetDir = Directory.Exists(Path.Combine(m.Dir, version));
        var versioned = Directory.EnumerateDirectories(m.Dir)
            .Any(d => Regex.IsMatch(Path.GetFileName(d), @"^\d+\.\d+$"));

        if (!hasTargetDir && !versioned && !Directory.Exists(Path.Combine(m.Dir, "Defs")))
            return "no_target_dir";

        return HasDll(m.Dir) ? "has_dll" : (hasTargetDir ? "xml_versioned" : "xml_only");
    }
}
