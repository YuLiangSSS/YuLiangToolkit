using YuLiangToolkit.Core.Storage;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Models;

/// <summary>
/// 纯规则层：临时 / 残留文件判定、删除保护名单、扫描根校验、盘符列表。
/// 全部是纯函数或只读查询，自检可以直接跑，不需要真删任何文件。
/// </summary>
public static class FileRules
{
    /// <summary>认定为「临时 / 残留」的完整文件名（不区分大小写）。</summary>
    private static readonly HashSet<string> TemporaryFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumbs.db", "ehthumbs.db", "desktop.ini", ".ds_store", "folder.ini",
    };

    /// <summary>认定为「临时 / 残留」的扩展名（不区分大小写）。</summary>
    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".log", ".dmp", ".old", ".bak", ".chk", ".crdownload", ".part", ".partial", ".!ut",
        ".~lock", ".swp", ".swo", ".gid", ".pid",
    };

    /// <summary>临时 / 残留文件命中的原因（没命中返回空串）。</summary>
    public static string TemporaryReason(string? fileNameOrPath)
    {
        var name = Path.GetFileName(fileNameOrPath ?? "");
        if (name.Length == 0) return "";

        // Office 的「~$ 开头」是文档锁文件，Word 关掉后常留在原地
        if (name.StartsWith("~$", StringComparison.Ordinal)) return "Office 文档锁文件残留";

        if (TemporaryFileNames.Contains(name)) return "系统缩略图 / 配置残留";

        var ext = Path.GetExtension(name);
        if (ext.Length > 0 && TemporaryExtensions.Contains(ext))
            return ext switch
            {
                ".log" => "日志文件",
                ".dmp" => "崩溃转储文件",
                ".bak" or ".old" => "备份 / 旧版本残留",
                ".crdownload" or ".part" or ".partial" or ".!ut" => "未完成的下载碎片",
                _ => "临时文件",
            };

        return "";
    }

    /// <summary>是不是临时 / 残留文件（纯判定，不带原因）。</summary>
    public static bool IsTemporaryFile(string? fileNameOrPath) => TemporaryReason(fileNameOrPath).Length > 0;

    /// <summary>
    /// 删除保护名单里的绝对路径（比较时统一做 <see cref="Path.GetFullPath(string)"/> + 忽略大小写）。
    /// <para>这些路径**自身**受保护；它们下面的普通文件仍可删（例如 C:\Windows\Temp 里的 .tmp）。
    /// 但 C:\Windows 本身、C:\Program Files 本身、盘符根、用户主目录本身一律拒绝。</para>
    /// </summary>
    public static IReadOnlyList<string> ProtectedPaths { get; } = BuildProtectedPaths();

    private static IReadOnlyList<string> BuildProtectedPaths()
    {
        var list = new List<string>();
        void Add(Environment.SpecialFolder folder)
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(path)) list.Add(path);
            }
            catch
            {
                // 取不到就跳过
            }
        }

        Add(Environment.SpecialFolder.Windows);
        Add(Environment.SpecialFolder.System);
        Add(Environment.SpecialFolder.SystemX86);
        Add(Environment.SpecialFolder.ProgramFiles);
        Add(Environment.SpecialFolder.ProgramFilesX86);
        Add(Environment.SpecialFolder.CommonApplicationData);
        Add(Environment.SpecialFolder.UserProfile);

        // 用户主目录下的这些也不能整个删
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                foreach (var name in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "AppData" })
                    list.Add(Path.Combine(profile, name));
            }
        }
        catch
        {
            // 忽略
        }

        return list;
    }

    /// <summary>
    /// 删除前的安全检查：被禁止删除时返回中文原因，允许删除返回空串。
    /// </summary>
    /// <param name="path">目标路径（文件或文件夹）。</param>
    /// <param name="isDirectory">是不是文件夹。</param>
    public static string CheckDeletable(string? path, bool isDirectory)
    {
        _ = isDirectory;
        if (string.IsNullOrWhiteSpace(path)) return "路径为空";

        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) { return "路径不合法：" + ex.Message; }

        full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.Length == 0) return "拒绝删除：这是磁盘根目录";

        // 盘符根 / UNC 根
        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent)) return "拒绝删除：这是磁盘根目录";

        // 系统盘根（GetDirectoryName("C:") 会返回 null，上面已挡；这里再兜一层）
        if (Path.GetPathRoot(full) is { Length: > 0 } root &&
            string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "拒绝删除：这是磁盘根目录";

        foreach (var protectedPath in ProtectedPaths)
        {
            string candidate;
            try { candidate = Path.GetFullPath(protectedPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { continue; }

            if (candidate.Length == 0) continue;
            if (string.Equals(full, candidate, StringComparison.OrdinalIgnoreCase))
                return "拒绝删除：这是系统 / 用户关键目录";
        }

        // 本程序自己所在目录（删了会把自己弄坏）
        try
        {
            var appDirectory = AppContext.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(appDirectory))
            {
                var appFull = Path.GetFullPath(appDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (appFull.Length > 0 && string.Equals(full, appFull, StringComparison.OrdinalIgnoreCase))
                    return "拒绝删除：这是本程序所在目录";
            }
        }
        catch
        {
            // 忽略
        }

        return "";
    }

    /// <summary>扫描根是否可用；不可用返回中文原因。</summary>
    public static string CheckScanRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "请先选择要扫描的磁盘或文件夹";
        try
        {
            var full = Path.GetFullPath(path);
            if (Directory.Exists(full)) return "";
            if (File.Exists(full)) return "这是一个文件，请选择文件夹或磁盘";
            return "路径不存在或目前不可访问：" + full;
        }
        catch (Exception ex)
        {
            return "路径不合法：" + ex.Message;
        }
    }

    /// <summary>规范化扫描根路径（去掉尾部斜杠但保留盘符根的「D:\」形式）。</summary>
    public static string NormalizeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full) ?? "";
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return root;
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>扫描根的显示名：盘符根显示「C:\」，其它显示最后一段目录名。</summary>
    public static string DisplayNameOfRoot(string normalizedRoot)
    {
        if (string.IsNullOrWhiteSpace(normalizedRoot)) return "";
        var root = Path.GetPathRoot(normalizedRoot) ?? "";
        if (string.Equals(normalizedRoot, root, StringComparison.OrdinalIgnoreCase)) return root;
        var name = Path.GetFileName(normalizedRoot);
        return string.IsNullOrWhiteSpace(name) ? normalizedRoot : name;
    }
}

/// <summary>一个可扫描的卷（盘符 + 卷标 + 容量）。</summary>
public sealed class DriveEntry
{
    /// <summary>构造一个卷。</summary>
    public DriveEntry(string root, string label, string format, long totalBytes, long freeBytes, string driveType)
    {
        Root = root;
        Label = label;
        Format = format;
        TotalBytes = totalBytes;
        FreeBytes = freeBytes;
        DriveType = driveType;
    }

    /// <summary>根路径（例如 <c>D:\</c>）。</summary>
    public string Root { get; }

    /// <summary>卷标（可能为空）。</summary>
    public string Label { get; }

    /// <summary>文件系统（NTFS / exFAT…）。</summary>
    public string Format { get; }

    /// <summary>总容量。</summary>
    public long TotalBytes { get; }

    /// <summary>可用空间。</summary>
    public long FreeBytes { get; }

    /// <summary>卷类型中文名（本地磁盘 / 可移动磁盘 / 网络驱动器…）。</summary>
    public string DriveType { get; }

    /// <summary>已用空间。</summary>
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);

    /// <summary>已用百分比 0 ~ 100。</summary>
    public double UsedRatio => TotalBytes <= 0 ? 0 : Math.Clamp((double)UsedBytes * 100.0 / TotalBytes, 0, 100);

    /// <summary>容量文案（「931 GB · 可用 174 GB」这种）。</summary>
    public string CapacityText => $"{FileSize.Format(TotalBytes)} · 可用 {FileSize.Format(FreeBytes)}";

    /// <summary>下拉框显示文本。</summary>
    public string DisplayText => string.IsNullOrWhiteSpace(Label)
        ? $"{Root}  ({CapacityText})"
        : $"{Root}  {Label}  ({CapacityText})";

    public override string ToString() => DisplayText;
}
