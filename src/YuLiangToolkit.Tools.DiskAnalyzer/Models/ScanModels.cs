using YuLiangToolkit.Core.Storage;
using FileSizeFormat = YuLiangToolkit.Core.Storage.FileSize;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Models;

/// <summary>扫描选项（界面 → 引擎，纯数据）。</summary>
public sealed record DiskScanOptions
{
    /// <summary>扫描根路径（盘符根「D:\」或任意文件夹）。</summary>
    public string RootPath { get; init; } = "";

    /// <summary>是否统计隐藏 / 系统文件。</summary>
    public bool IncludeHidden { get; init; } = true;

    /// <summary>顺带收集「最大的文件」前多少个（0 = 不收集）。</summary>
    public int TopFileCount { get; init; } = 100;

    /// <summary>顺带收集「临时 / 残留文件」清单。</summary>
    public bool CollectTemporaryFiles { get; init; } = true;

    /// <summary>「非常大的文件」阈值（MB）。</summary>
    public int LargeFileMinMb { get; init; } = 100;

    /// <summary>「最旧的文件」截止时间（早于它的进清单）。</summary>
    public DateTime OldFileBefore { get; init; } = DateTime.MinValue;

    /// <summary>「最旧的文件」最多收多少个。</summary>
    public int OldFileCount { get; init; } = 200;
}

/// <summary>扫描进度（后台线程定时上报）。</summary>
public sealed record DiskScanProgress(
    long Bytes,
    int Files,
    int Folders,
    string CurrentPath,
    TimeSpan Elapsed)
{
    /// <summary>已扫描规模的人类可读摘要。</summary>
    public string SummaryText => $"{Files:N0} 个文件 · {Folders:N0} 个文件夹 · {FileSize.Format(Bytes)}";
}

/// <summary>扫描结果（一次性交给界面；之后不再变化）。</summary>
public sealed class DiskScanResult
{
    /// <summary>扫描根节点。</summary>
    public required DiskNode Root { get; init; }

    /// <summary>开始时间。</summary>
    public DateTime StartedAt { get; init; }

    /// <summary>耗时。</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>因为没权限 / 被占用而跳过的条目数。</summary>
    public int SkippedCount { get; init; }

    /// <summary>因为取消而提前结束。</summary>
    public bool Cancelled { get; init; }

    /// <summary>最大的文件（已按大小降序）。</summary>
    public IReadOnlyList<DiskFileEntry> LargestFiles { get; init; } = Array.Empty<DiskFileEntry>();

    /// <summary>临时 / 残留文件（已按大小降序）。</summary>
    public IReadOnlyList<DiskFileEntry> TemporaryFiles { get; init; } = Array.Empty<DiskFileEntry>();

    /// <summary>临时 / 残留文件合计大小。</summary>
    public long TemporaryBytes { get; init; }

    /// <summary>非常大的文件（超过阈值，按大小降序）。</summary>
    public IReadOnlyList<DiskFileEntry> LargeFiles { get; init; } = Array.Empty<DiskFileEntry>();

    /// <summary>最旧的文件（按修改时间升序）。</summary>
    public IReadOnlyList<DiskFileEntry> OldFiles { get; init; } = Array.Empty<DiskFileEntry>();

    /// <summary>文件类型统计（按合计大小降序）。</summary>
    public IReadOnlyList<FileTypeStat> FileTypes { get; init; } = Array.Empty<FileTypeStat>();

    /// <summary>状态栏摘要。</summary>
    public string SummaryText =>
        $"{Root.FileCount:N0} 个文件 · {Root.FolderCount:N0} 个文件夹 · {Root.SizeText}"
        + (SkippedCount > 0 ? $" · 跳过 {SkippedCount:N0} 项（无权限）" : "")
        + $" · 耗时 {FormatElapsed(Elapsed)}";

    /// <summary>耗时文案（秒 / 分秒）。</summary>
    public static string FormatElapsed(TimeSpan elapsed)
        => elapsed.TotalSeconds < 60
            ? $"{elapsed.TotalSeconds:0.0} 秒"
            : $"{(int)elapsed.TotalMinutes} 分 {elapsed.Seconds} 秒";
}

/// <summary>结果表里的一行文件（最大 / 临时 / 最旧共用）。</summary>
public sealed class DiskFileEntry : IDiskRow
{
    /// <summary>构造一行。</summary>
    public DiskFileEntry(string fullPath, long sizeBytes, DateTime lastWriteTime, string reason = "")
    {
        FullPath = fullPath;
        SizeBytes = sizeBytes;
        LastWriteTime = lastWriteTime;
        Reason = reason;
    }

    /// <summary>右键菜单 / 行按钮用的动作集合（共享实例）。</summary>
    public DiskRowActions Actions => DiskRowActions.Instance;

    /// <summary>完整路径。</summary>
    public string FullPath { get; }

    /// <summary>文件名。</summary>
    public string Name => Path.GetFileName(FullPath);

    /// <summary>永远不是文件夹（这一行只代表文件）。</summary>
    public bool IsDirectory => false;

    /// <summary>所在文件夹。</summary>
    public string DirectoryPath => Path.GetDirectoryName(FullPath) ?? "";

    /// <summary>扩展名（小写含点）。</summary>
    public string Extension => Path.GetExtension(FullPath).ToLowerInvariant();

    /// <summary>大小（字节）。</summary>
    public long SizeBytes { get; }

    /// <summary>大小文案。</summary>
    public string SizeText => FileSize.Format(SizeBytes);

    /// <summary>修改时间。</summary>
    public DateTime LastWriteTime { get; }

    /// <summary>修改时间文案。</summary>
    public string ModifiedText => LastWriteTime == default ? "—" : LastWriteTime.ToString("yyyy-MM-dd HH:mm");

    /// <summary>命中原因（例如「临时 / 残留文件」「超过 100 MB」）。</summary>
    public string Reason { get; }

    /// <summary>距今多久的文案（用于「最旧的文件」）。</summary>
    public string AgeText
    {
        get
        {
            if (LastWriteTime == default) return "—";
            var days = (DateTime.Now - LastWriteTime).TotalDays;
            if (days < 1) return "今天";
            if (days < 30) return $"{(int)days} 天前";
            if (days < 365) return $"{(int)(days / 30)} 个月前";
            return $"{(int)(days / 365)} 年前";
        }
    }
}

/// <summary>按扩展名聚合的统计行。</summary>
public sealed class FileTypeStat
{
    /// <summary>构造一行。</summary>
    public FileTypeStat(string extension, int fileCount, long totalBytes, long maxBytes)
    {
        Extension = extension;
        FileCount = fileCount;
        TotalBytes = totalBytes;
        MaxBytes = maxBytes;
    }

    /// <summary>扩展名（小写含点；没有扩展名是「(无扩展名)」）。</summary>
    public string Extension { get; }

    /// <summary>该类型文件数量。</summary>
    public int FileCount { get; }

    /// <summary>合计大小。</summary>
    public long TotalBytes { get; }

    /// <summary>单个最大文件的大小。</summary>
    public long MaxBytes { get; }

    /// <summary>单文件平均大小（字节）。</summary>
    public long AverageBytes => FileCount <= 0 ? 0 : TotalBytes / FileCount;

    /// <summary>合计大小文案。</summary>
    public string TotalText => FileSize.Format(TotalBytes);

    /// <summary>平均大小文案。</summary>
    public string AverageText => FileSize.Format(AverageBytes);

    /// <summary>最大单文件文案。</summary>
    public string MaxText => FileSize.Format(MaxBytes);

    /// <summary>数量文案。</summary>
    public string CountText => $"{FileCount:N0}";

    /// <summary>合计占扫描总量的百分比（由界面在生成快照时填）。</summary>
    public double Ratio { get; internal set; }

    /// <summary>百分比文案。</summary>
    public string RatioText => Ratio <= 0 ? "—" : $"{Ratio:0.0}%";

    /// <summary>显示图标 / 类型的友好名（图片 / 视频 / 音频 / 压缩包 / 文档 / 程序 / 其它）。</summary>
    public string CategoryName => FileCategory.OfExtension(Extension);
}

/// <summary>一组重复文件（内容完全相同）。</summary>
public sealed class DuplicateGroup
{
    /// <summary>构造一组。</summary>
    public DuplicateGroup(string hash, long fileSize, IReadOnlyList<DiskFileEntry> files)
    {
        Hash = hash;
        FileSize = fileSize;
        Files = files;
    }

    /// <summary>内容哈希（SHA-256 十六进制）。</summary>
    public string Hash { get; }

    /// <summary>每个文件的大小。</summary>
    public long FileSize { get; }

    /// <summary>同内容的文件列表。</summary>
    public IReadOnlyList<DiskFileEntry> Files { get; }

    /// <summary>组内文件数。</summary>
    public int Count => Files.Count;

    /// <summary>多占的空间（= (文件数 − 1) × 单文件大小；删掉多余的就能回收这么多）。</summary>
    public long WastedBytes => FileSize * Math.Max(0, Count - 1);

    /// <summary>单文件大小文案。</summary>
    public string SizeText => FileSizeFormat.Format(FileSize);

    /// <summary>可回收空间文案。</summary>
    public string WastedText => FileSizeFormat.Format(WastedBytes);

    /// <summary>组标题（例如「3 个相同文件 · 每组 2.1 MB」）。</summary>
    public string Title => $"{Count} 个相同文件 · 每个 {SizeText}";

    /// <summary>可回收空间描述。</summary>
    public string WastedLabel => $"可回收 {WastedText}";
}

/// <summary>重复文件查找的进度。</summary>
public sealed record DuplicateScanProgress(string Stage, int Current, int Total)
{
    /// <summary>阶段文案。</summary>
    public string Text => Total <= 0 ? Stage : $"{Stage} {Current:N0} / {Total:N0}";
}

/// <summary>扩展名 → 大类（只用于界面分类显示与图标，纯函数）。</summary>
public static class FileCategory
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".svg", ".heic", ".avif", ".psd",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts", ".rmvb", ".3gp",
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".wma", ".opus", ".aiff", ".ape",
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst", ".iso", ".cab", ".tgz",
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".txt", ".md", ".rtf", ".csv", ".odt", ".ods",
    };

    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".msi", ".pdb", ".lib", ".so", ".node", ".jar", ".winmd", ".nupkg",
    };

    /// <summary>扩展名所属大类（认不出返回「其它」，没有扩展名返回「无扩展名」）。</summary>
    public static string OfExtension(string? extension)
    {
        var ext = (extension ?? "").Trim().ToLowerInvariant();
        if (ext.Length == 0) return "无扩展名";
        if (ImageExtensions.Contains(ext)) return "图片";
        if (VideoExtensions.Contains(ext)) return "视频";
        if (AudioExtensions.Contains(ext)) return "音频";
        if (ArchiveExtensions.Contains(ext)) return "压缩包";
        if (DocumentExtensions.Contains(ext)) return "文档";
        if (ProgramExtensions.Contains(ext)) return "程序 / 库";
        return "其它";
    }

    /// <summary>扩展名 → 小图标（列表里显示用）。</summary>
    public static string IconOf(string? extension) => OfExtension(extension) switch
    {
        "图片" => "🖼️",
        "视频" => "🎬",
        "音频" => "🎵",
        "压缩包" => "🗜️",
        "文档" => "📄",
        "程序 / 库" => "⚙️",
        "无扩展名" => "❓",
        _ => "📄",
    };
}
