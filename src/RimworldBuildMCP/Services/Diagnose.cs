using System.Reflection.Metadata;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RimworldBuildServer.Services;

/// <summary>
/// 跨工具归因：把日志里“找不到某个类型”的报错，反查成“哪个模组引用了它 / 谁应该定义它”。
/// 串起 rimworld-log（报错文本）→ rimworld-build（静态扫描）→ rimworld-loadout（是否启用）。
/// </summary>
public static class Diagnose
{
    public sealed class Row
    {
        public string Type = "";
        public bool InVanilla;
        public List<string> DefinedBy = new();     // 真的定义了这个类型的模组
        public List<string> ReferencedBy = new();  // 引用了这个类型的模组
        public List<string> XmlRefs = new();       // XML 里 Class= 引用了它的模组
        public string Verdict = "";
    }

    private static readonly Regex[] Patterns =
    {
        new(@"Could not load type '([^']+)'", RegexOptions.IgnoreCase),
        new(@"Could not resolve cross-reference to ([^\s,]+)", RegexOptions.IgnoreCase),
        new(@"[Tt]ype '([A-Za-z_][A-Za-z0-9_.`+<>\[\]]*)'", RegexOptions.None),
        new(@"MissingMethodException.*?([A-Z][A-Za-z0-9_.]+)\.[A-Za-z_][A-Za-z0-9_]*", RegexOptions.None)
    };

    public static List<string> ExtractTypes(string text, int max = 40)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var re in Patterns)
        {
            foreach (Match m in re.Matches(text))
            {
                var raw = m.Groups[1].Value.Trim();
                var comma = raw.IndexOf(',');
                if (comma > 0) raw = raw[..comma].Trim();
                raw = raw.Replace("+", ".").Trim('\'', '"', '[', ']', ' ');
                if (raw.Length < 3 || raw.Length > 200) continue;
                if (!seen.Add(raw)) continue;
                found.Add(raw);
                if (found.Count >= max) return found;
            }
        }
        return found;
    }

    private static string FullName(System.Reflection.Metadata.MetadataReader md, System.Reflection.Metadata.TypeReferenceHandle h)
    {
        var tr = md.GetTypeReference(h);
        var ns = md.GetString(tr.Namespace);
        var name = md.GetString(tr.Name);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    private static bool Defines(System.Reflection.Metadata.MetadataReader md, string full)
    {
        foreach (var h in md.TypeDefinitions)
        {
            var td = md.GetTypeDefinition(h);
            var ns = md.GetString(td.Namespace);
            var name = md.GetString(td.Name);
            var candidate = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
            if (string.Equals(candidate, full, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static Dictionary<string, List<string>> ScanDlls(
        IEnumerable<string> dlls, HashSet<string> targets, Dictionary<string, string> dllToMod)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in targets) map[t] = new List<string>();

        foreach (var dll in dlls)
        {
            try
            {
                using var fs = new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var pe = new System.Reflection.PortableExecutable.PEReader(fs);
                if (!pe.HasMetadata) continue;
                var md = pe.GetMetadataReader();
                var mod = dllToMod.TryGetValue(dll, out var m) ? m : Path.GetFileName(dll);

                foreach (var h in md.TypeReferences)
                {
                    var full = FullName(md, h);
                    if (!targets.Contains(full)) continue;
                    var list = map[full];
                    if (!list.Contains(mod)) list.Add(mod);
                }

                foreach (var h in md.TypeDefinitions)
                {
                    var td = md.GetTypeDefinition(h);
                    var ns = md.GetString(td.Namespace);
                    var name = md.GetString(td.Name);
                    var candidate = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
                    if (!targets.Contains(candidate)) continue;
                    var tag = mod + " (定义)";
                    if (!map[candidate].Contains(tag)) map[candidate].Add(tag);
                }
            }
            catch { }
        }
        return map;
    }

    public static Dictionary<string, List<string>> ScanXml(IEnumerable<string> modRoots, HashSet<string> targets)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in targets) map[t] = new List<string>();

        foreach (var root in modRoots)
        {
            if (!Directory.Exists(root)) continue;
            var modName = Path.GetFileName(root);

            // 只看 Defs / Patches：Languages、DefInjected 里的 XML 是翻译，不会出现 Class=，
            // 全量扫会把时间全花在几千个语言文件上。
            var files = new List<string>();
            foreach (var sub in new[] { "Defs", "Patches", "1.6", "1.7" })
            {
                var dir = Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.xml", SearchOption.AllDirectories))
                    {
                        if (f.Contains(@"\Languages\", StringComparison.OrdinalIgnoreCase)) continue;
                        if (f.Contains(@"\DefInjected\", StringComparison.OrdinalIgnoreCase)) continue;
                        files.Add(f);
                    }
                }
                catch { }
            }

            foreach (var f in files)
            {
                string text;
                try
                {
                    if (new FileInfo(f).Length > 8 * 1024 * 1024) continue;
                    text = File.ReadAllText(f);
                }
                catch { continue; }

                foreach (var t in targets)
                {
                    if (text.Contains(t, StringComparison.Ordinal) && !map[t].Contains(modName))
                        map[t].Add(modName);
                }
            }
        }
        return map;
    }

    /// <summary>读 ModsConfig.xml，返回已启用 packageId 集合。</summary>
    public static HashSet<string> EnabledMods(string root, string version)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new[]
        {
            Path.Combine(root, version + "-SaveData", "Config", "ModsConfig.xml"),
            Path.Combine(root, "1.7-SaveData", "Config", "ModsConfig.xml"),
            Path.Combine(root, "1.6-SaveData", "Config", "ModsConfig.xml")
        };
        var path = candidates.FirstOrDefault(File.Exists);
        if (path == null) return set;
        try
        {
            var doc = XDocument.Load(path);
            var active = doc.Root?.Element("activeMods");
            if (active == null) return set;
            foreach (var li in active.Elements("li"))
            {
                var v = li.Value.Trim();
                if (v.Length > 0) set.Add(v);
            }
        }
        catch { }
        return set;
    }
}


