using System.Text.RegularExpressions;

namespace RimworldBuildServer.Services;

/// <summary>
/// 装完 DLL 之后收掉同一个 DLL 的旧备份，只留最近几个。
/// 每装一次留一个 <c>&lt;名字&gt;.dll.bak_yyyyMMdd_HHmmss</c>，不改就一年堆出几百个，
/// Assemblies 目录既难读、又让「回滚到哪一份」变成猜。
/// </summary>
public static class BackupPruner
{
    /// <summary>保留几个。和 MicvChanLoadout\Tools\prune-backups.ps1 的默认值一致。</summary>
    public const int DefaultKeep = 3;

    public sealed record Result(int Kept, string[] Removed, string[] KeptNames, string? Warning);

    /// <summary>
    /// 只认 <paramref name="installedDll"/> 自己的备份：形如 <c>Loadout.dll.bak_20261205_165013</c>。
    /// 同目录里别的 DLL 的备份、人手改成 .bak 的、以及任何不匹配的都不碰。
    /// 删不动不抛：安装已经成功了，收旧备份失败只落一条警告回给调用方。
    /// </summary>
    public static Result Prune(string installedDll, int keep = DefaultKeep)
    {
        var dir = Path.GetDirectoryName(installedDll);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return new Result(0, Array.Empty<string>(), Array.Empty<string>(), "prune-skipped: 目录不存在 " + dir);

        var stem = Path.GetFileName(installedDll);
        var pattern = new Regex(@"^" + Regex.Escape(stem) + @"\.bak_(\d{8}_\d{6})$", RegexOptions.IgnoreCase);

        var found = new List<(string Path, string Stamp)>();
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var m = pattern.Match(Path.GetFileName(file));
            if (m.Success) found.Add((file, m.Groups[1].Value));
        }

        // 按名字里的时间戳排，不看 LastWriteTime：拷文件会刷新写入时间，名字才是造备份那一刻。
        var sorted = found.OrderByDescending(f => f.Stamp, StringComparer.Ordinal).ToList();
        var kept = sorted.Take(Math.Max(0, keep)).ToList();
        var drop = sorted.Skip(Math.Max(0, keep)).ToList();

        var removed = new List<string>();
        var warnings = new List<string>();
        foreach (var f in drop)
        {
            try
            {
                File.Delete(f.Path);
                removed.Add(Path.GetFileName(f.Path));
            }
            catch (IOException ex)
            {
                warnings.Add("prune-failed: 删不掉 " + Path.GetFileName(f.Path) + "（" + ex.Message + "）");
            }
            catch (UnauthorizedAccessException ex)
            {
                warnings.Add("prune-failed: 删不掉 " + Path.GetFileName(f.Path) + "（" + ex.Message + "）");
            }
        }

        return new Result(kept.Count, removed.ToArray(),
            kept.Select(k => Path.GetFileName(k.Path)).ToArray(),
            warnings.Count == 0 ? null : string.Join("; ", warnings));
    }
}
