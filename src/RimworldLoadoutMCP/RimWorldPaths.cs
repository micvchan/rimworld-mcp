using System;
using System.Collections.Generic;
using System.IO;

namespace RimworldLoadoutServer;

/// <summary>
/// 路径解析。所有路径都可用环境变量覆盖，找不到时抛可操作的错误，而不是静默使用某个人的硬盘路径。
///   RIMWORLD_ROOT  = 包含 1.6 / 1.7 子目录的父目录，例如 E:\RimWorld
///   RIMWORLD_STEAM = Steam 根目录，例如 D:\Steam
///   RIMWORLD_MODS  = 本地自建模组目录，默认 &lt;Steam&gt;\steamapps\common\RimWorld\Mods
/// </summary>
internal static class RimWorldPaths
{
    public const string WorkshopAppId = "294100";
    public const string HarmonyWorkshopId = "2009463077";

    private static string? _steam;

    public static string Root
    {
        get
        {
            var env = Clean(Environment.GetEnvironmentVariable("RIMWORLD_ROOT"));
            if (env != null) return env;

            var steam = SteamRootOrNull;
            if (steam != null)
            {
                var guess = Path.Combine(steam, "steamapps", "common", "RimWorld");
                // 只有当它确实带着版本子目录（1.6 / 1.7）时才认，避免把游戏安装目录误当成工作根目录
                if (Directory.Exists(Path.Combine(guess, "1.7")) || Directory.Exists(Path.Combine(guess, "1.6")))
                    return guess;
            }

            throw new InvalidOperationException(
                "找不到 RimWorld 目录。请设置环境变量 RIMWORLD_ROOT，指向包含 1.6 / 1.7 子目录的父目录（例如 E:\\RimWorld）。");
        }
    }

    public static string? SteamRootOrNull
    {
        get
        {
            if (_steam != null) return _steam;

            var env = Clean(Environment.GetEnvironmentVariable("RIMWORLD_STEAM"));
            if (env != null && Directory.Exists(env)) return _steam = env;

            foreach (var c in Candidates())
            {
                try
                {
                    if (Directory.Exists(Path.Combine(c, "steamapps"))) return _steam = c;
                }
                catch { }
            }
            return null;
        }
    }

    public static string SteamRoot =>
        SteamRootOrNull ?? throw new InvalidOperationException(
            "找不到 Steam 目录。请设置环境变量 RIMWORLD_STEAM（例如 D:\\Steam）。");

    public static string WorkshopDir =>
        Path.Combine(SteamRoot, "steamapps", "workshop", "content", WorkshopAppId);

    public static string? HarmonyWorkshopDirOrNull
    {
        get
        {
            var steam = SteamRootOrNull;
            if (steam == null) return null;
            var p = Path.Combine(steam, "steamapps", "workshop", "content", WorkshopAppId, HarmonyWorkshopId);
            return Directory.Exists(p) ? p : null;
        }
    }

    public static string? LocalModsDir
    {
        get
        {
            var env = Clean(Environment.GetEnvironmentVariable("RIMWORLD_MODS"));
            if (env != null && Directory.Exists(env)) return env;

            var steam = SteamRootOrNull;
            if (steam == null) return null;
            var p = Path.Combine(steam, "steamapps", "common", "RimWorld", "Mods");
            return Directory.Exists(p) ? p : null;
        }
    }

    private static IEnumerable<string> Candidates()
    {
        foreach (var d in new[] { "C", "D", "E", "F", "G", "H" })
        {
            yield return $@"{d}:\Program Files (x86)\Steam";
            yield return $@"{d}:\Program Files\Steam";
            yield return $@"{d}:\Steam";
            yield return $@"{d}:\SteamLibrary";
        }
    }

    private static string? Clean(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s!.Trim().TrimEnd('\\', '/');
}

