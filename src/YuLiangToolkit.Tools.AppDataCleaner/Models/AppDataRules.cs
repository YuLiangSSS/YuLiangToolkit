using System.IO;
using System.Text;

namespace YuLiangToolkit.Tools.AppDataCleaner.Models;

/// <summary>AppData 清理的纯规则层：根目录、保护名单、启发式风险判断、应用名匹配。</summary>
public static class AppDataRules
{
    /// <summary>系统 / 平台目录名（规范化后精确匹配，工具禁止删除）。</summary>
    public static IReadOnlySet<string> ProtectedNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "packages", "programs", "windows", "windowsapps", "provisioning",
        "connecteddevicesplatform", "comms", "grouppolicy", "system32", "syswow64",
        "applicationdata", "appdata", "default", "public",
    };

    private static readonly string[] SafeKeywords =
    {
        "cache", "caches", "cache2", "codecache", "gpucache", "shadercache", "dawncache", "d3dscache",
        "crashpad", "crashdumps", "crashreports", "temp", "tmp", "logs", "log", "thumbnails",
        "blob_storage", "webcache", "cachestorage", "serviceworker", "iconcache", "thumbcache",
        "recent", "dumps",
    };

    private static readonly string[] CautionAppKeywords =
    {
        "chrome", "chromium", "edge", "firefox", "brave", "opera", "vivaldi", "safari",
        "discord", "slack", "teams", "wechat", "weixin", "qq", "telegram", "whatsapp", "signal", "line",
        "steam", "epicgameslauncher", "battle.net", "riot", "minecraft", "roblox", "ubisoft", "ea",
        "obs", "spotify", "adobe", "nvidia", "amd", "intel", "dropbox", "onedrive", "google", "mozilla",
    };

    private static readonly string[] DangerKeywords =
    {
        "save", "saves", "savegame", "savegames", "profile", "profiles", "userdata", "user data",
        "account", "accounts", "token", "tokens", "wallet", "password", "passwords", "credential",
        "database", "databases", "mail", "messages", "chathistory", "history", "documents",
        "pictures", "videos", "music", "desktop", "onedrive",
    };

    /// <summary>三个 AppData 根目录（不存在就返回空；不创建）。</summary>
    public static IReadOnlyList<(AppDataRootKind Kind, string Path)> GetRoots()
    {
        var result = new List<(AppDataRootKind, string)>();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localLow = string.IsNullOrWhiteSpace(userProfile)
            ? ""
            : Path.Combine(userProfile, "AppData", "LocalLow");

        if (!string.IsNullOrWhiteSpace(local) && Directory.Exists(local))
            result.Add((AppDataRootKind.Local, local));
        if (!string.IsNullOrWhiteSpace(roaming) && Directory.Exists(roaming))
            result.Add((AppDataRootKind.Roaming, roaming));
        if (!string.IsNullOrWhiteSpace(localLow) && Directory.Exists(localLow))
            result.Add((AppDataRootKind.LocalLow, localLow));
        return result;
    }

    /// <summary>把名字规范化：小写、去掉公司后缀 / 空格 / 标点，便于比较。</summary>
    public static string NormalizeName(string? name)
    {
        var text = (name ?? "").Trim().ToLowerInvariant();
        foreach (var suffix in new[] { " incorporated", " inc", " llc", " ltd", " corporation", " corp", " gmbh", " co.", " company" })
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal)) text = text[..^suffix.Length];
        }

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch)) builder.Append(ch);
        }
        return builder.ToString();
    }

    /// <summary>是不是系统 / 平台保护目录（只看顶层名字）。</summary>
    public static bool IsProtectedName(string? name) => ProtectedNames.Contains(NormalizeName(name));

    /// <summary>
    /// 规则初判（不会联网）：先看保护名单，再看明确的危险 / 安全 / 谨慎关键词；认不出 = Unknown。
    /// </summary>
    public static AppDataClassification Classify(string name, bool isDirectory)
    {
        var normalized = NormalizeName(name);
        if (IsProtectedName(name))
            return new(AppDataRiskLevel.Protected, "系统 / 平台目录，删了可能影响 Windows 或已安装程序", "不要删除");

        if (!isDirectory)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is ".tmp" or ".temp" or ".log" or ".dmp" or ".old" or ".bak" or ".crdownload" or ".part")
                return new(AppDataRiskLevel.Safe, "临时 / 日志 / 下载残留文件", "可以清理");
            if (ext is ".db" or ".sqlite" or ".json" or ".xml" or ".ini" or ".cfg" or ".dat")
                return new(AppDataRiskLevel.Caution, "可能是某个应用的配置 / 数据库文件", "先确认用途，建议先备份");
            return new(AppDataRiskLevel.Unknown, "不认识的文件类型", "建议先 AI 分析或不要动");
        }

        if (DangerKeywords.Any(keyword => normalized.Contains(keyword, StringComparison.Ordinal)))
            return new(AppDataRiskLevel.Danger, "名称像用户数据 / 存档 / 账号目录，清理可能丢数据", "不建议删除");

        if (SafeKeywords.Any(keyword => normalized == keyword || normalized.EndsWith(keyword, StringComparison.Ordinal)))
            return new(AppDataRiskLevel.Safe, "名称像缓存 / 临时 / 日志目录，通常可以重新生成", "可以清理");

        if (CautionAppKeywords.Any(keyword => normalized.Contains(keyword, StringComparison.Ordinal)))
            return new(AppDataRiskLevel.Caution, "像已安装应用的配置或缓存目录，可能同时包含登录状态 / 本地数据", "先确认，建议保留登录状态 / 聊天记录");

        return new(AppDataRiskLevel.Unknown, "没有识别出这个文件夹属于哪个应用", "建议先 AI 分析或不要动");
    }

    /// <summary>应用名匹配打分（0 = 不匹配；100 = 完全同名）。纯函数，自检可测。</summary>
    public static int MatchScore(string? folderName, string? appDisplayName, string? installLocation = null)
    {
        var folder = NormalizeName(folderName);
        var app = NormalizeName(appDisplayName);
        if (folder.Length < 3 || app.Length == 0) return 0;

        if (string.Equals(folder, app, StringComparison.Ordinal)) return 100;
        if (app.StartsWith(folder, StringComparison.Ordinal) || app.Contains(folder, StringComparison.Ordinal)) return 86;
        if (folder.StartsWith(app, StringComparison.Ordinal) && app.Length >= 4) return 78;

        var folderTokens = Tokenize(folderName);
        var appTokens = Tokenize(appDisplayName);
        var overlap = folderTokens.Intersect(appTokens, StringComparer.OrdinalIgnoreCase).Count();
        if (overlap >= 2) return 68;
        if (overlap == 1 && folderTokens.Any(token => token.Length >= 4 && appTokens.Contains(token, StringComparer.OrdinalIgnoreCase)))
            return 60;

        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            var install = NormalizeName(Path.GetFileName(installLocation.TrimEnd('\\', '/')));
            if (install.Length >= 3 && (install == folder || install.Contains(folder, StringComparison.Ordinal) ||
                                        folder.Contains(install, StringComparison.Ordinal)))
                return 55;
        }

        return 0;
    }

    /// <summary>路径是否在 AppData 三个根目录之内（删除前的安全边界）。</summary>
    public static bool IsInsideAppData(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            foreach (var (_, root) in GetRoots())
            {
                var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch
        {
            // 忽略非法路径
        }
        return false;
    }

    private static IReadOnlyList<string> Tokenize(string? text)
    {
        var raw = (text ?? "").ToLowerInvariant();
        return raw.Split(new[] { ' ', '-', '_', '.', '(', ')', '[', ']', '/', '\\' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length >= 2)
            .ToList();
    }
}
