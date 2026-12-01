using System;

namespace RimworldLoadoutServer.Services;

/// <summary>
/// 识别本机的 RimArcho。它同样会写 ModsConfig.xml（备份名 <c>ModsConfig.xml.rimarcho.bak</c>），
/// 所以我们只在它不接管的时候当主力，否则给出提示，避免两边互相覆盖。
/// </summary>
internal static class RimArcho
{
    public static string DataDir => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RimArcho");

    public static bool Installed => System.IO.Directory.Exists(DataDir);

    public static string BackupPath(string root, string version) => System.IO.Path.Combine(
        root, version + "-SaveData", "Config", "ModsConfig.xml.rimarcho.bak");

    /// <summary>存在 rimarcho 备份 = 这份 ModsConfig 至少被 RimArcho 写过一次。</summary>
    public static bool ManagesModsConfig(string root, string version) =>
        System.IO.File.Exists(BackupPath(root, version));

    /// <summary>两边都会写同一个 ModsConfig.xml，但 RimArcho 编辑的是它自己的一份 workspace 副本，
    /// 只在 save 时才落盘。所以我们写进去的顺序会让它的副本变成过期版本，它下一次 save 就按旧列表覆盖回来 ——
    /// 这不是 bug，是两个工具对同一个文件的所有权没有约定。写之前先问一句，比事后解释便宜。</summary>
    public static string ConflictSummary =>
        "RimArcho 也管这份 ModsConfig（备份 ModsConfig.xml.rimarcho.bak 在同一个目录）。它编辑的是自己的 workspace 副本，" +
        "只在 archo save 时落盘。我们直接写会让那份副本过期，RimArcho 下一次 save 会按它自己的列表覆盖回来。";

    public static object Describe(string root, string version)
    {
        var backup = BackupPath(root, version);
        var managed = System.IO.File.Exists(backup);
        return new
        {
            installed = Installed,
            dataDir = Installed ? DataDir : null,
            modsConfigManaged = managed,
            backup = managed ? backup : null,
            note = managed
                ? "ModsConfig 由 RimArcho 管理：它下次 save / launch 会用自己的列表覆盖这里写入的顺序。要么用 archo 排序后再保存，要么先在 RimArcho 里关掉这份配置的自动保存。"
                : Installed
                    ? "检测到 RimArcho，但这份 ModsConfig 还没有它的备份，当前按普通配置处理。"
                    : null
        };
    }
}
