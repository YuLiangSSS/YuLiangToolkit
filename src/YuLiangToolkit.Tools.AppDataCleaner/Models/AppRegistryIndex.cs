using Microsoft.Win32;

namespace YuLiangToolkit.Tools.AppDataCleaner.Models;

/// <summary>注册表里查到的一个已安装应用（只读）。</summary>
public sealed record RegistryAppInfo(string DisplayName, string Publisher, string InstallLocation, int MatchScore);

/// <summary>
/// 读注册表「卸载」项，把 AppData 文件夹名和已安装应用对上号。
/// 只读 HKLM / HKLM-WOW6432Node / HKCU 三处，不写任何注册表。
/// </summary>
public sealed class AppRegistryIndex
{
    private static readonly Lazy<AppRegistryIndex> LazyDefault = new(() => new AppRegistryIndex(), true);

    /// <summary>进程级共享实例（第一次访问时读注册表，之后复用）。</summary>
    public static AppRegistryIndex Default => LazyDefault.Value;

    private readonly IReadOnlyList<(string DisplayName, string Publisher, string InstallLocation)> _apps;

    /// <summary>正常运行时用默认构造函数（读本机注册表）。</summary>
    public AppRegistryIndex() : this(ReadRegistryApps())
    {
    }

    /// <summary>自检 / 测试可注入固定应用列表，不读注册表。</summary>
    public AppRegistryIndex(IEnumerable<(string DisplayName, string Publisher, string InstallLocation)> apps)
    {
        _apps = apps?.ToList() ?? new List<(string, string, string)>();
    }

    /// <summary>按文件夹名匹配最像的应用；没有匹配返回 null。</summary>
    public RegistryAppInfo? Match(string folderName)
    {
        RegistryAppInfo? best = null;
        foreach (var app in _apps)
        {
            var score = AppDataRules.MatchScore(folderName, app.DisplayName, app.InstallLocation);
            if (score <= 0) continue;
            if (best is null || score > best.MatchScore)
                best = new RegistryAppInfo(app.DisplayName, app.Publisher, app.InstallLocation, score);
        }
        return best;
    }

    private static IReadOnlyList<(string DisplayName, string Publisher, string InstallLocation)> ReadRegistryApps()
    {
        var result = new List<(string, string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, path) in new[]
                 {
                     (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var uninstall = root.OpenSubKey(path);
                if (uninstall is null) continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = uninstall.OpenSubKey(subName);
                        if (appKey is null) continue;
                        var displayName = (appKey.GetValue("DisplayName") as string ?? "").Trim();
                        if (displayName.Length == 0) continue;
                        if (appKey.GetValue("SystemComponent") is int system && system == 1) continue;
                        if (!seen.Add(displayName)) continue;
                        result.Add((displayName,
                            (appKey.GetValue("Publisher") as string ?? "").Trim(),
                            (appKey.GetValue("InstallLocation") as string ?? "").Trim()));
                    }
                    catch
                    {
                        // 单个应用读失败不影响整体
                    }
                }
            }
            catch
            {
                // 某个注册表视图不可读时跳过
            }
        }
        return result;
    }
}
