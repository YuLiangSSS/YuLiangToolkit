using System.Text.Json.Serialization;
using YuLiangToolkit.Core.Configuration;

namespace YuLiangToolkit.Tools.DiskAnalyzer;

/// <summary>「磁盘分析器」的配置 → <c>Config\disk-analyzer\config.json</c>。</summary>
public sealed class DiskAnalyzerConfig : ToolConfig
{
    /// <summary>功能 Id（Data / Config 小文件夹名）。</summary>
    public const string ToolId = "disk-analyzer";

    private string _lastPath = "";
    private string _viewMode = DiskViewModes.Pie;
    private int _topFileCount = 100;
    private int _largeFileMinMb = 100;
    private int _oldFileDays = 365;
    private int _minDuplicateSizeKb = 1024;
    private bool _includeTemporaryFiles = true;
    private bool _includeHidden = true;
    private bool _deletePermanently;
    private bool _confirmBeforeDelete = true;
    private bool _autoScanOnOpen;

    /// <summary>上次扫描的路径（打开页面时回填输入框，不自动扫描）。</summary>
    public string LastPath
    {
        get => _lastPath;
        set => Set(ref _lastPath, value ?? "");
    }

    /// <summary>可视化方式：pie（饼图）/ treemap（矩形树图）。见 <see cref="DiskViewModes"/>。</summary>
    public string ViewMode
    {
        get => _viewMode;
        set => Set(ref _viewMode, DiskViewModes.Normalize(value));
    }

    /// <summary>「最大的文件」列表取前多少个（20 ~ 500，默认 100）。</summary>
    public int TopFileCount
    {
        get => _topFileCount;
        set => Set(ref _topFileCount, Math.Clamp(value, 20, 500));
    }

    /// <summary>「非常大的文件」阈值（MB，默认 100）。</summary>
    public int LargeFileMinMb
    {
        get => _largeFileMinMb;
        set => Set(ref _largeFileMinMb, Math.Clamp(value, 1, 1024 * 100));
    }

    /// <summary>「最旧的文件」保留天数（默认 365 天前）。</summary>
    public int OldFileDays
    {
        get => _oldFileDays;
        set => Set(ref _oldFileDays, Math.Clamp(value, 1, 365 * 20));
    }

    /// <summary>重复文件「最小大小」（KB，默认 1024 = 1 MB；小文件查重又慢又没意义）。</summary>
    public int MinDuplicateSizeKb
    {
        get => _minDuplicateSizeKb;
        set => Set(ref _minDuplicateSizeKb, Math.Clamp(value, 0, 1024 * 1024));
    }

    /// <summary>「临时文件」页签是否把临时 / 残留文件也算进结果（关掉就只看统计，不算文件）。</summary>
    public bool IncludeTemporaryFiles
    {
        get => _includeTemporaryFiles;
        set => Set(ref _includeTemporaryFiles, value);
    }

    /// <summary>扫描时是否包含隐藏文件 / 文件夹（默认包含，否则 AppData 这类目录整块看不到）。</summary>
    public bool IncludeHidden
    {
        get => _includeHidden;
        set => Set(ref _includeHidden, value);
    }

    /// <summary>右键删除走「永久删除」而不是回收站（默认关 = 都能还原）。</summary>
    public bool DeletePermanently
    {
        get => _deletePermanently;
        set => Set(ref _deletePermanently, value);
    }

    /// <summary>删除前二次确认（默认开）。</summary>
    public bool ConfirmBeforeDelete
    {
        get => _confirmBeforeDelete;
        set => Set(ref _confirmBeforeDelete, value);
    }

    /// <summary>打开页面时自动扫描一次上次的路径（默认关：全盘扫描很重）。</summary>
    public bool AutoScanOnOpen
    {
        get => _autoScanOnOpen;
        set => Set(ref _autoScanOnOpen, value);
    }

    /// <summary>可视化方式的枚举视图（不落盘）。</summary>
    [JsonIgnore]
    public DiskAreaViewMode ViewModeValue => _viewMode == DiskViewModes.Treemap
        ? DiskAreaViewMode.Treemap
        : DiskAreaViewMode.Pie;
}

/// <summary>可视化方式的字符串常量（配置里存字符串，老配置写坏了也能自动回退）。</summary>
public static class DiskViewModes
{
    /// <summary>饼图。</summary>
    public const string Pie = "pie";

    /// <summary>矩形树图。</summary>
    public const string Treemap = "treemap";

    /// <summary>规范化：认不出的一律回饼图。</summary>
    public static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        Treemap or "tree" or "矩形" => Treemap,
        _ => Pie,
    };
}

/// <summary>可视化方式（界面绑定用）。</summary>
public enum DiskAreaViewMode
{
    /// <summary>饼图（扇形 + 引线标签）。</summary>
    Pie,

    /// <summary>矩形树图（squarified treemap）。</summary>
    Treemap,
}
