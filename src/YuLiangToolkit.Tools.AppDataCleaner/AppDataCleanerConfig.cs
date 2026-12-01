using YuLiangToolkit.Core.Configuration;

namespace YuLiangToolkit.Tools.AppDataCleaner;

/// <summary>「AppData 清理」的配置 → <c>Config\appdata-cleaner\config.json</c>。</summary>
public sealed class AppDataCleanerConfig : ToolConfig
{
    /// <summary>功能 Id（Data / Config 小文件夹名）。</summary>
    public const string ToolId = "appdata-cleaner";

    private bool _includeLocal = true;
    private bool _includeRoaming = true;
    private bool _includeLocalLow = true;
    private int _minSizeMb = 1;
    private string _searchText = "";
    private bool _showProtectedEntries = true;
    private bool _autoScanOnOpen;
    private bool _confirmBeforeDelete = true;
    private bool _enableWebSearch = true;
    private int _aiBatchSize = 6;

    /// <summary>是否扫描 <c>%LOCALAPPDATA%</c>（默认开）。</summary>
    public bool IncludeLocal
    {
        get => _includeLocal;
        set => Set(ref _includeLocal, value);
    }

    /// <summary>是否扫描 <c>%APPDATA%</c>（默认开）。</summary>
    public bool IncludeRoaming
    {
        get => _includeRoaming;
        set => Set(ref _includeRoaming, value);
    }

    /// <summary>是否扫描 <c>%USERPROFILE%\AppData\LocalLow</c>（默认开）。</summary>
    public bool IncludeLocalLow
    {
        get => _includeLocalLow;
        set => Set(ref _includeLocalLow, value);
    }

    /// <summary>只显示大于等于这个大小的项（MB，默认 1；0 = 全部显示）。</summary>
    public int MinSizeMb
    {
        get => _minSizeMb;
        set => Set(ref _minSizeMb, Math.Max(0, value));
    }

    /// <summary>搜索词（按名字 / 路径 / 匹配到的应用过滤）。</summary>
    public string SearchText
    {
        get => _searchText;
        set => Set(ref _searchText, value ?? "");
    }

    /// <summary>是否显示系统保护项（默认显示但禁止删除；关掉列表更干净）。</summary>
    public bool ShowProtectedEntries
    {
        get => _showProtectedEntries;
        set => Set(ref _showProtectedEntries, value);
    }

    /// <summary>打开页面时自动扫描一次（默认关：AppData 条目多，第一次进来点「扫描 / 刷新」更可控）。</summary>
    public bool AutoScanOnOpen
    {
        get => _autoScanOnOpen;
        set => Set(ref _autoScanOnOpen, value);
    }

    /// <summary>删除前是否二次确认（默认开）。</summary>
    public bool ConfirmBeforeDelete
    {
        get => _confirmBeforeDelete;
        set => Set(ref _confirmBeforeDelete, value);
    }

    /// <summary>AI 分析时是否允许联网搜索补充资料（默认开，走全局搜索设置）。</summary>
    public bool EnableWebSearch
    {
        get => _enableWebSearch;
        set => Set(ref _enableWebSearch, value);
    }

    /// <summary>每次发给 AI 的条目数（3 ~ 12，默认 6；越大越省请求次数，但单次更容易被截断）。</summary>
    public int AiBatchSize
    {
        get => _aiBatchSize;
        set => Set(ref _aiBatchSize, Math.Clamp(value, 3, 12));
    }
}
