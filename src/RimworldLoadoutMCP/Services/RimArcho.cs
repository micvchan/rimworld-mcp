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
