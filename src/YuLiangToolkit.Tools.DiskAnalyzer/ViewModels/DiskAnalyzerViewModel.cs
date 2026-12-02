using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Tools.AppDataCleaner.ViewModels;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;
using YuLiangToolkit.Tools.DiskAnalyzer.Services;
using Microsoft.Win32;

namespace YuLiangToolkit.Tools.DiskAnalyzer.ViewModels;

/// <summary>
/// 「磁盘分析器」的 ViewModel：
/// 选盘 / 选文件夹 → 后台扫描出整棵大小树 → 左树右图（饼图 / 矩形树图）对照看，
/// 下钻到任意节点看它的子项，再切到「文件类型 / 最大的文件 / 临时文件 / 重复文件 / 最旧的文件」做专项清理。
///
/// <para>第二个页签直接复用原「AppData 清理」的 ViewModel（首次切过去才创建，不切不建）。</para>
/// </summary>
public sealed class DiskAnalyzerViewModel : ToolViewModelBase
{
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _duplicateCts;
    private DiskScanResult? _result;
    private DiskNode? _root;
    private DiskNode? _selectedNode;
    private string _searchText = "";
    private int _sectionIndex;
    private int _tabIndex;
    private AppDataCleanerViewModel? _appDataViewModel;
    private IReadOnlyList<DuplicateGroup> _duplicateGroups = Array.Empty<DuplicateGroup>();

    public DiskAnalyzerViewModel() : base(DiskAnalyzerConfig.ToolId)
    {
        Cfg = LoadConfig<DiskAnalyzerConfig>();

        ViewModeOptions = OptionItem.From(
            (DiskViewModes.Pie, "饼图"),
            (DiskViewModes.Treemap, "矩形树图"));

        ScanCommand = new AsyncRelayCommand(_ => ScanAsync(), _ => !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelScan(), _ => IsBusy);
        BrowseFolderCommand = new RelayCommand(_ => BrowseFolder());
        RefreshDrivesCommand = new RelayCommand(_ => RefreshDrives());
        GoUpCommand = new RelayCommand(_ => GoUp(), _ => _selectedNode?.Parent is not null);
        GoRootCommand = new RelayCommand(_ => SelectNode(_root), _ => _root is not null);
        OpenSelectedCommand = new RelayCommand(_ => OpenSelectedNode(), _ => _selectedNode is not null);
        FindDuplicatesCommand = new AsyncRelayCommand(_ => FindDuplicatesAsync(), _ => _root is not null && !IsBusy);
        CancelDuplicatesCommand = new RelayCommand(_ => _duplicateCts?.Cancel(), _ => _duplicateCts is not null);
        ExportCommand = new RelayCommand(_ => ExportCurrentSection(), _ => _root is not null);
        ToggleSettingsCommand = new RelayCommand(_ => ToggleSettings());
        CloseSettingsCommand = new RelayCommand(_ => IsSettingsVisible = false);
        ResetSettingsCommand = new RelayCommand(_ => ResetSettings());

        Cfg.PropertyChanged += OnConfigChanged;

        DiskRowActions.Instance.Status += OnRowStatus;
        DiskRowActions.Instance.Deleted += OnRowDeleted;

        RefreshDrives();
        ScanPath = string.IsNullOrWhiteSpace(Cfg.LastPath) ? (Drives.FirstOrDefault()?.Root ?? "C:\\") : Cfg.LastPath;
        RefreshDrives(); // 上次路径的盘符可能和之前选中的不同，再对一次下拉
        ProgressText = "";

        // 开发调试：YLT_DISK_TAB=appdata 直接落在 AppData 页签（截图验收用）
        if (string.Equals(Environment.GetEnvironmentVariable("YLT_DISK_TAB"), "appdata",
                StringComparison.OrdinalIgnoreCase))
        {
            TabIndex = 1;
        }

        // 开发调试：YLT_DISK_SETTINGS=1 打开设置面板（截图验收用）
        if (Environment.GetEnvironmentVariable("YLT_DISK_SETTINGS") is { Length: > 0 })
        {
            IsSettingsVisible = true;
        }

        Log("磁盘分析器：选择磁盘或文件夹后点「扫描」，只会读取文件大小与时间，不修改任何文件。");
        Log("删除默认送进回收站，可以还原；盘符根 / 系统目录 / 用户关键目录禁止删除。");
        StatusText = "就绪：选一个磁盘或文件夹开始扫描。";

        if (Cfg.AutoScanOnOpen && !IsScreenshotMode && FileRules.CheckScanRoot(ScanPath).Length == 0)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => ScanCommand.Execute(null)));
        }
        else if (Environment.GetEnvironmentVariable("YLT_DISK_AUTOSCAN") is { Length: > 0 })
        {
            // 开发调试：配合 YLT_SHOT_TOOL=disk-analyzer 截图验收，扫描跑完再截（不算进普通启动路径）
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => ScanCommand.Execute(null)));
        }
    }

    // ---------------------------------------------------------------- 配置 / 选项

    /// <summary>工具配置。</summary>
    public DiskAnalyzerConfig Cfg { get; }

    /// <summary>可视化方式下拉。</summary>
    public IReadOnlyList<OptionItem<string>> ViewModeOptions { get; }

    /// <summary>当前可视化方式（写配置并刷新画布）。</summary>
    public OptionItem<string> SelectedViewMode
    {
        get => OptionItem<string>.Find(ViewModeOptions, Cfg.ViewMode) ?? ViewModeOptions[0];
        set
        {
            if (value is null || Cfg.ViewMode == value.Value) return;
            Cfg.ViewMode = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPieMode));
            OnPropertyChanged(nameof(IsTreemapMode));
            RaiseSeriesChanged();
        }
    }

    /// <summary>当前是不是饼图（视图里切显隐）。</summary>
    public bool IsPieMode => Cfg.ViewModeValue == DiskAreaViewMode.Pie;

    /// <summary>当前是不是矩形树图。</summary>
    public bool IsTreemapMode => !IsPieMode;

    /// <summary>扫描路径（可手输 / 从盘符下拉选 / 浏览文件夹）。</summary>
    public string ScanPath
    {
        get => Cfg.LastPath;
        set
        {
            var text = value ?? "";
            if (Cfg.LastPath == text) return;
            Cfg.LastPath = text;
            OnPropertyChanged();
        }
    }

    /// <summary>搜索框（过滤当前子项列表 / 文件清单）。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value ?? "")) return;
            RefreshCurrentEntries();
            RefreshSectionLists();
        }
    }

    // ---------------------------------------------------------------- 页签

    /// <summary>页签索引：0 = 磁盘分析，1 = AppData 清理。</summary>
    public int TabIndex
    {
        get => _tabIndex;
        set
        {
            if (!Set(ref _tabIndex, value)) return;
            OnPropertyChanged(nameof(IsDiskTab));
            OnPropertyChanged(nameof(IsAppDataTab));
            if (value == 1) EnsureAppDataViewModel();
        }
    }

    /// <summary>当前在磁盘分析页签（RadioButton 双向绑定；只在置 true 时生效）。</summary>
    public bool IsDiskTab
    {
        get => TabIndex == 0;
        set
        {
            if (value) TabIndex = 0;
        }
    }

    /// <summary>当前在 AppData 清理页签（RadioButton 双向绑定；只在置 true 时生效）。</summary>
    public bool IsAppDataTab
    {
        get => TabIndex == 1;
        set
        {
            if (value) TabIndex = 1;
        }
    }

    /// <summary>AppData 清理的 ViewModel（首次切到该页签才创建）。</summary>
    public AppDataCleanerViewModel? AppDataViewModel
    {
        get => _appDataViewModel;
        private set => Set(ref _appDataViewModel, value);
    }

    private void EnsureAppDataViewModel()
    {
        if (_appDataViewModel is not null) return;
        AppDataViewModel = new AppDataCleanerViewModel();
        AppDataViewModelChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>AppData 清理的 ViewModel 建好后通知视图（视图据此创建并挂上原工具页面）。</summary>
    public event EventHandler? AppDataViewModelChanged;

    // ---------------------------------------------------------------- 设置面板

    private bool _isSettingsVisible;

    /// <summary>设置面板是否展开（⚙ 设置）。</summary>
    public bool IsSettingsVisible
    {
        get => _isSettingsVisible;
        private set
        {
            if (!Set(ref _isSettingsVisible, value)) return;
            OnPropertyChanged(nameof(SettingsToggleText));
        }
    }

    /// <summary>工具条上那个按钮的文字（展开 / 收起两态）。</summary>
    public string SettingsToggleText => IsSettingsVisible ? "⚙ 收起设置" : "⚙ 设置";

    /// <summary>展开 / 收起设置面板。</summary>
    public RelayCommand ToggleSettingsCommand { get; }

    /// <summary>关闭设置面板（面板右上角 ×）。</summary>
    public RelayCommand CloseSettingsCommand { get; }

    /// <summary>把本工具的业务设置全部改回默认（不动上次扫描路径）。</summary>
    public RelayCommand ResetSettingsCommand { get; }

    /// <summary>删除方式说明（跟着「永久删除」勾选变，避免用户误以为还能还原）。</summary>
    public string DeleteModeHint => Cfg.DeletePermanently
        ? "右键「删除」= 直接永久删除，不进回收站、不可还原。"
        : "右键「删除」= 送进回收站，可以还原；「永久删除…」那一项始终单独确认。";

    /// <summary>「最大的文件」数量文案。</summary>
    public string TopFileCountText => $"{Cfg.TopFileCount} 个";

    /// <summary>「最旧的文件」天数文案。</summary>
    public string OldFileDaysText => $"{Cfg.OldFileDays} 天";

    /// <summary>「非常大的文件」阈值文案。</summary>
    public string LargeFileMinText => $"{Cfg.LargeFileMinMb} MB";

    /// <summary>查重最小文件大小文案。</summary>
    public string MinDuplicateSizeText => Cfg.MinDuplicateSizeKb >= 1024
        ? $"{Cfg.MinDuplicateSizeKb / 1024.0:0.#} MB"
        : $"{Cfg.MinDuplicateSizeKb} KB";

    private void ToggleSettings() => IsSettingsVisible = !IsSettingsVisible;

    private void ResetSettings()
    {
        Cfg.ViewMode = DiskViewModes.Pie;
        Cfg.TopFileCount = 100;
        Cfg.LargeFileMinMb = 100;
        Cfg.OldFileDays = 365;
        Cfg.MinDuplicateSizeKb = 1024;
        Cfg.IncludeTemporaryFiles = true;
        Cfg.IncludeHidden = true;
        Cfg.DeletePermanently = false;
        Cfg.ConfirmBeforeDelete = true;
        Cfg.AutoScanOnOpen = false;
        StatusText = "已恢复默认设置（上次扫描的路径没动）";
    }

    // ---------------------------------------------------------------- 磁盘 / 路径

    /// <summary>本机可用卷。</summary>
    public ObservableCollection<DriveEntry> Drives { get; } = new();

    private DriveEntry? _selectedDrive;

    /// <summary>当前选中的卷（选中即把路径填进输入框，不自动扫描）。</summary>
    public DriveEntry? SelectedDrive
    {
        get => _selectedDrive;
        set
        {
            if (!Set(ref _selectedDrive, value) || value is null) return;
            ScanPath = value.Root;
        }
    }

    private void RefreshDrives()
    {
        var previousRoot = SelectedDrive?.Root;
        Drives.Clear();
        foreach (var drive in DriveCatalog.List()) Drives.Add(drive);

        // 优先保持上次选中的卷；没有就按当前路径的盘符选一个（否则下拉框一片空白）
        var keep = Drives.FirstOrDefault(d => string.Equals(d.Root, previousRoot, StringComparison.OrdinalIgnoreCase))
                   ?? Drives.FirstOrDefault(d => string.Equals(d.Root, PathOfRoot(ScanPath),
                       StringComparison.OrdinalIgnoreCase));

        _selectedDrive = keep;
        OnPropertyChanged(nameof(SelectedDrive));
        OnPropertyChanged(nameof(DriveSummary));
    }

    /// <summary>路径所属的盘符根（例如 <c>D:\Games</c> → <c>D:\</c>）。</summary>
    private static string PathOfRoot(string? path)
    {
        try { return string.IsNullOrWhiteSpace(path) ? "" : Path.GetPathRoot(Path.GetFullPath(path)) ?? ""; }
        catch { return ""; }
    }

    /// <summary>卷摘要（状态栏 / 提示用：哪些盘、还有多少可用）。</summary>
    public string DriveSummary => Drives.Count == 0
        ? "没有找到可用磁盘"
        : string.Join(" · ", Drives.Select(d => $"{d.Root.TrimEnd('\\')} {FileSize.Format(d.FreeBytes)} 可用"));

    private void BrowseFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择要分析的文件夹",
            Multiselect = false,
        };
        if (Directory.Exists(ScanPath)) dialog.InitialDirectory = ScanPath;
        if (dialog.ShowDialog() == true) ScanPath = dialog.FolderName;
    }

    // ---------------------------------------------------------------- 树 / 导航

    /// <summary>扫描根节点（TreeView 的 ItemsSource）。</summary>
    public DiskNode? Root
    {
        get => _root;
        private set
        {
            if (!Set(ref _root, value)) return;
            OnPropertyChanged(nameof(HasResult));
            OnPropertyChanged(nameof(RootName));
        }
    }

    /// <summary>是否有扫描结果。</summary>
    public bool HasResult => _root is not null;

    /// <summary>根名称（标签用）。</summary>
    public string RootName => _root?.Name ?? "";

    /// <summary>当前选中的节点。</summary>
    public DiskNode? SelectedNode
    {
        get => _selectedNode;
        private set
        {
            if (!Set(ref _selectedNode, value)) return;
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(SelectedPathText));
            OnPropertyChanged(nameof(SelectedMetaText));
            OnPropertyChanged(nameof(BreadcrumbText));
            RefreshCurrentEntries();
        }
    }

    /// <summary>当前节点名。</summary>
    public string SelectedTitle => _selectedNode is null
        ? "未选择"
        : $"{_selectedNode.Icon} {_selectedNode.Name}";

    /// <summary>当前节点路径。</summary>
    public string SelectedPathText => _selectedNode?.FullPath ?? "";

    /// <summary>当前节点大小 / 数量 / 占比。</summary>
    public string SelectedMetaText
    {
        get
        {
            if (_selectedNode is null) return "扫描后在左侧树里点一个文件夹，这里会显示它下面谁最占地方。";
            var ratio = RatioOf(_selectedNode);
            return $"{_selectedNode.SizeText} · {_selectedNode.FileCount:N0} 个文件 · "
                   + $"{_selectedNode.FolderCount:N0} 个文件夹"
                   + (ratio > 0 ? $" · 占 {ratio:0.0}%" : "");
        }
    }

    /// <summary>面包屑（根 › 子 › 孙）。</summary>
    public string BreadcrumbText
    {
        get
        {
            if (_selectedNode is null) return "";
            var parts = new List<string>();
            var node = _selectedNode;
            while (node is not null)
            {
                parts.Add(node.Name);
                node = node.Parent;
            }
            parts.Reverse();
            return string.Join("  ›  ", parts);
        }
    }

    /// <summary>当前节点的子项（右侧下块的主列表）。</summary>
    public ObservableCollection<DiskEntry> CurrentEntries { get; } = new();

    /// <summary>饼图 / 矩形树图的数据源（子项名称 + 大小）。</summary>
    public IReadOnlyList<(string Name, long Size)> CurrentSeries { get; private set; } =
        Array.Empty<(string, long)>();

    private void SelectNode(DiskNode? node)
    {
        if (node is null) return;
        SelectedNode = node;
    }

    /// <summary>树里点了某一项（视图 code-behind 调用）。</summary>
    public void SelectNodeFromTree(DiskNode? node) => SelectNode(node);

    private void GoUp()
    {
        if (_selectedNode?.Parent is not null) SelectNode(_selectedNode.Parent);
    }

    private void OpenSelectedNode()
    {
        if (_selectedNode is null) return;
        if (!FileActions.Open(_selectedNode.FullPath, out var error)) StatusText = error;
    }

    private double RatioOf(DiskNode node)
        => _root is null || _root.SizeBytes <= 0 ? 0 : (double)node.SizeBytes * 100.0 / _root.SizeBytes;

    private void RefreshCurrentEntries()
    {
        CurrentEntries.Clear();
        var node = _selectedNode;
        if (node is null)
        {
            CurrentSeries = Array.Empty<(string, long)>();
            OnPropertyChanged(nameof(CurrentSeries));
            return;
        }

        var search = SearchText.Trim();
        var reference = node.SizeBytes;
        var children = node.Children ?? new List<DiskNode>();
        var series = new List<(string Name, long Size)>();

        foreach (var child in children)
        {
            if (search.Length > 0 && !child.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
            CurrentEntries.Add(new DiskEntry(child, reference));
            series.Add((child.Name, child.SizeBytes));
        }

        CurrentSeries = series;
        OnPropertyChanged(nameof(CurrentSeries));
        OnPropertyChanged(nameof(CurrentCountText));
    }

    /// <summary>当前子项数量文案。</summary>
    public string CurrentCountText => CurrentEntries.Count == 0
        ? (_selectedNode is null ? "" : "这个节点下没有子项")
        : $"共 {CurrentEntries.Count:N0} 项 · 合计 {_selectedNode?.SizeText}";
    // ---------------------------------------------------------------- 扫描

    /// <summary>开始扫描。</summary>
    public AsyncRelayCommand ScanCommand { get; }

    /// <summary>停止扫描。</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>浏览文件夹。</summary>
    public RelayCommand BrowseFolderCommand { get; }

    /// <summary>刷新磁盘列表。</summary>
    public RelayCommand RefreshDrivesCommand { get; }

    /// <summary>回到上一级。</summary>
    public RelayCommand GoUpCommand { get; }

    /// <summary>回到根节点。</summary>
    public RelayCommand GoRootCommand { get; }

    /// <summary>打开当前节点。</summary>
    public RelayCommand OpenSelectedCommand { get; }

    /// <summary>查找重复文件。</summary>
    public AsyncRelayCommand FindDuplicatesCommand { get; }

    /// <summary>取消重复文件查找。</summary>
    public RelayCommand CancelDuplicatesCommand { get; }

    /// <summary>导出当前页签的 CSV。</summary>
    public RelayCommand ExportCommand { get; }

    private async Task ScanAsync()
    {
        var guard = FileRules.CheckScanRoot(ScanPath);
        if (guard.Length > 0)
        {
            StatusText = guard;
            return;
        }

        var rootPath = FileRules.NormalizeRoot(ScanPath);
        ScanPath = rootPath;

        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;
        IsBusy = true;
        Progress = 0;
        ProgressText = "正在扫描…";
        StatusText = $"正在扫描 {rootPath} …";
        Log($"===== 开始扫描 {rootPath} =====");
        RefreshDrives();

        var options = new DiskScanOptions
        {
            RootPath = rootPath,
            IncludeHidden = Cfg.IncludeHidden,
            TopFileCount = Cfg.TopFileCount,
            CollectTemporaryFiles = Cfg.IncludeTemporaryFiles,
            LargeFileMinMb = Cfg.LargeFileMinMb,
            OldFileBefore = DateTime.Now.AddDays(-Cfg.OldFileDays),
            OldFileCount = 200,
        };

        var progress = new Progress<DiskScanProgress>(report =>
        {
            ProgressText = $"{report.Files:N0} 个文件 · {FileSize.Format(report.Bytes)}";
            StatusText = $"正在扫描：{ShortenPath(report.CurrentPath)}";
        });

        try
        {
            var result = await DiskScanner.ScanAsync(options, progress, token);
            ApplyResult(result);
        }
        catch (OperationCanceledException)
        {
            StatusText = "扫描已取消";
            Log("===== 扫描已取消 =====");
        }
        catch (Exception ex)
        {
            StatusText = "扫描失败：" + ex.Message;
            Log("扫描失败：" + ex);
        }
        finally
        {
            IsBusy = false;
            _scanCts = null;
            Progress = 0;
        }
    }

    private void ApplyResult(DiskScanResult result)
    {
        _result = result;
        _duplicateGroups = Array.Empty<DuplicateGroup>();
        DuplicateGroups.Clear();

        Root = result.Root;
        SelectNode(result.Root);

        RefreshSectionLists();
        RaiseSeriesChanged();

        StatusText = result.Cancelled
            ? "扫描已取消（以下是已扫到的部分）"
            : result.SummaryText;

        Log($"扫描完成：{result.SummaryText}");
        if (result.TemporaryBytes > 0)
            Log($"临时 / 残留文件 {result.TemporaryFiles.Count:N0} 个，合计 {FileSize.Format(result.TemporaryBytes)}");
        if (result.SkippedCount > 0)
            Log($"有 {result.SkippedCount:N0} 项因权限 / 占用被跳过（大小会略小于实际）");
    }

    private void CancelScan()
    {
        _scanCts?.Cancel();
        StatusText = "正在停止扫描…";
    }

    private static string ShortenPath(string path)
        => path.Length <= 70 ? path : "…" + path[^68..];

    // ---------------------------------------------------------------- 下块：专项列表

    /// <summary>下块当前的列表页签：0 子项 / 1 文件类型 / 2 最大的文件 / 3 临时文件 / 4 重复文件 / 5 最旧。</summary>
    public int SectionIndex
    {
        get => _sectionIndex;
        set
        {
            if (!Set(ref _sectionIndex, value)) return;
            OnPropertyChanged(nameof(IsSubItemsSection));
            OnPropertyChanged(nameof(IsFileTypeSection));
            OnPropertyChanged(nameof(IsLargestSection));
            OnPropertyChanged(nameof(IsTemporarySection));
            OnPropertyChanged(nameof(IsDuplicateSection));
            OnPropertyChanged(nameof(IsOldSection));
            OnPropertyChanged(nameof(SectionTitle));
            OnPropertyChanged(nameof(SectionHint));
        }
    }

    /// <summary>当前是「子项」页签（RadioButton 双向绑定；只在置 true 时生效）。</summary>
    public bool IsSubItemsSection
    {
        get => SectionIndex == 0;
        set
        {
            if (value) SectionIndex = 0;
        }
    }

    /// <summary>当前是「文件类型」页签。</summary>
    public bool IsFileTypeSection
    {
        get => SectionIndex == 1;
        set
        {
            if (value) SectionIndex = 1;
        }
    }

    /// <summary>当前是「最大的文件」页签。</summary>
    public bool IsLargestSection
    {
        get => SectionIndex == 2;
        set
        {
            if (value) SectionIndex = 2;
        }
    }

    /// <summary>当前是「临时文件」页签。</summary>
    public bool IsTemporarySection
    {
        get => SectionIndex == 3;
        set
        {
            if (value) SectionIndex = 3;
        }
    }

    /// <summary>当前是「重复文件」页签。</summary>
    public bool IsDuplicateSection
    {
        get => SectionIndex == 4;
        set
        {
            if (value) SectionIndex = 4;
        }
    }

    /// <summary>当前是「最旧的文件」页签。</summary>
    public bool IsOldSection
    {
        get => SectionIndex == 5;
        set
        {
            if (value) SectionIndex = 5;
        }
    }

    /// <summary>下块标题。</summary>
    public string SectionTitle => SectionIndex switch
    {
        1 => "文件类型统计",
        2 => "最大的文件",
        3 => "临时 / 残留文件",
        4 => "重复文件",
        5 => "最旧的文件",
        _ => "子项",
    };

    /// <summary>下块说明。</summary>
    public string SectionHint => SectionIndex switch
    {
        1 => "按扩展名聚合：哪种文件最占空间，一眼看得出来",
        2 => $"整个扫描范围内最大的文件（前 {Cfg.TopFileCount} 个）",
        3 => "日志 / 崩溃转储 / 未完成下载 / 文档锁文件残留，通常可以清理",
        4 => "内容完全相同的文件（先按大小和首尾哈希初筛，再做完整 SHA-256 校验）",
        5 => $"{Cfg.OldFileDays} 天没动过的文件，适合整理归档",
        _ => "当前节点下的直接子项，点一下就能继续下钻",
    };

    /// <summary>文件类型统计。</summary>
    public ObservableCollection<FileTypeStat> FileTypes { get; } = new();

    /// <summary>最大的文件。</summary>
    public ObservableCollection<DiskFileEntry> LargestFiles { get; } = new();

    /// <summary>非常大的文件。</summary>
    public ObservableCollection<DiskFileEntry> LargeFiles { get; } = new();

    /// <summary>临时 / 残留文件。</summary>
    public ObservableCollection<DiskFileEntry> TemporaryFiles { get; } = new();

    /// <summary>最旧的文件。</summary>
    public ObservableCollection<DiskFileEntry> OldFiles { get; } = new();

    /// <summary>重复文件分组。</summary>
    public ObservableCollection<DuplicateGroup> DuplicateGroups { get; } = new();

    /// <summary>临时文件合计文案。</summary>
    public string TemporarySummary => _result is null
        ? ""
        : $"{_result.TemporaryFiles.Count:N0} 个 · 合计 {FileSize.Format(_result.TemporaryBytes)}";

    /// <summary>重复文件合计文案。</summary>
    public string DuplicateSummary
    {
        get
        {
            if (_duplicateGroups.Count == 0) return "还没查找（点右上角「查找重复文件」）";
            var wasted = _duplicateGroups.Sum(static group => group.WastedBytes);
            var files = _duplicateGroups.Sum(static group => group.Count);
            return $"{_duplicateGroups.Count:N0} 组 · {files:N0} 个文件 · 可回收 {FileSize.Format(wasted)}";
        }
    }

    /// <summary>是否有重复文件结果。</summary>
    public bool HasDuplicates => _duplicateGroups.Count > 0;

    private void RefreshSectionLists()
    {
        FileTypes.Clear();
        LargestFiles.Clear();
        LargeFiles.Clear();
        TemporaryFiles.Clear();
        OldFiles.Clear();

        if (_result is null)
        {
            OnPropertyChanged(nameof(TemporarySummary));
            return;
        }

        var search = SearchText.Trim();

        foreach (var stat in _result.FileTypes)
            if (search.Length == 0 || stat.Extension.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                stat.CategoryName.Contains(search, StringComparison.OrdinalIgnoreCase))
                FileTypes.Add(stat);

        foreach (var file in _result.LargestFiles) LargestFiles.Add(file);
        foreach (var file in _result.LargeFiles) LargeFiles.Add(file);

        foreach (var file in _result.TemporaryFiles)
            if (search.Length == 0 || file.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                FileRules.TemporaryReason(file.Name).Contains(search, StringComparison.OrdinalIgnoreCase))
                TemporaryFiles.Add(file);

        foreach (var file in _result.OldFiles) OldFiles.Add(file);

        OnPropertyChanged(nameof(TemporarySummary));
    }

    /// <summary>是否正在查找重复文件（区别于「正在扫描」：两个按钮各自显隐）。</summary>
    public bool IsDuplicateFinding => _duplicateCts is not null;

    private async Task FindDuplicatesAsync()
    {
        if (_root is null) return;

        _duplicateCts = new CancellationTokenSource();
        var token = _duplicateCts.Token;
        IsBusy = true;
        OnPropertyChanged(nameof(IsDuplicateFinding));
        ProgressText = "正在查找重复文件…";
        StatusText = "正在查找重复文件…";
        Log($"===== 开始查找重复文件（{Cfg.MinDuplicateSizeKb} KB 以上）=====");
        SectionIndex = 4;

        var progress = new Progress<DuplicateScanProgress>(report => { ProgressText = report.Text; });

        try
        {
            var minBytes = (long)Cfg.MinDuplicateSizeKb * 1024;
            var groups = await DuplicateFinder.FindAsync(_root, minBytes, progress, token);

            _duplicateGroups = groups;
            DuplicateGroups.Clear();
            foreach (var group in groups) DuplicateGroups.Add(group);

            OnPropertyChanged(nameof(DuplicateSummary));
            OnPropertyChanged(nameof(HasDuplicates));
            StatusText = groups.Count == 0
                ? "没有找到内容完全相同的文件"
                : $"找到 {groups.Count:N0} 组重复文件，可回收 {FileSize.Format(groups.Sum(g => g.WastedBytes))}";
            Log(StatusText);
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消重复文件查找";
            Log("===== 重复文件查找已取消 =====");
        }
        catch (Exception ex)
        {
            StatusText = "查找重复文件失败：" + ex.Message;
            Log("查找重复文件失败：" + ex);
        }
        finally
        {
            IsBusy = false;
            _duplicateCts = null;
            OnPropertyChanged(nameof(IsDuplicateFinding));
            Progress = 0;
        }
    }

    private void ExportCurrentSection()
    {
        if (_result is null) return;

        var (content, defaultName) = SectionIndex switch
        {
            1 => (ScanExporter.BuildFileTypeCsv(FileTypes), "文件类型统计.csv"),
            2 => (ScanExporter.BuildFileListCsv(LargestFiles, "最大的文件"), "最大的文件.csv"),
            3 => (ScanExporter.BuildFileListCsv(TemporaryFiles, "临时文件"), "临时文件.csv"),
            4 => (ScanExporter.BuildDuplicateCsv(DuplicateGroups), "重复文件.csv"),
            5 => (ScanExporter.BuildFileListCsv(OldFiles, "最旧的文件"), "最旧的文件.csv"),
            _ => (ScanExporter.BuildTreeCsv(_root ?? _result.Root), "磁盘分析.csv"),
        };

        var dialog = new SaveFileDialog
        {
            Title = "导出 CSV（Excel 可直接打开）",
            Filter = "CSV 文件|*.csv|所有文件|*.*",
            FileName = defaultName,
        };
        if (dialog.ShowDialog() != true) return;

        if (ScanExporter.Write(dialog.FileName, content, out var error))
        {
            StatusText = "已导出：" + dialog.FileName;
            Log("已导出：" + dialog.FileName);
        }
        else
        {
            StatusText = error;
        }
    }

    // ---------------------------------------------------------------- 删除后同步

    /// <summary>某一项被删掉后，把它的大小从所有祖先节点里减掉，并刷新列表。</summary>
    private void OnRowDeleted(IDiskRow row)
    {
        var isDirectory = row.IsDirectory;
        var removedBytes = row.SizeBytes;

        // 从整棵树里摘掉这个节点（树是按大小排好序的，删完重排一次）
        var node = FindNode(_root, row.FullPath);
        if (node?.Parent is not null)
        {
            node.Parent.Children?.Remove(node);
            AdjustAncestors(node.Parent, removedBytes, 1, isDirectory ? 1 : 0);
        }
        else if (removedBytes > 0 && _root is not null)
        {
            // 找不到节点（例如从清单里删的）：只调整大小，数量按 1 个文件算
            AdjustAncestors(_root, removedBytes, 1, 0);
        }

        // 各清单里也去掉
        RemoveFromList(LargestFiles, row.FullPath);
        RemoveFromList(LargeFiles, row.FullPath);
        RemoveFromList(TemporaryFiles, row.FullPath);
        RemoveFromList(OldFiles, row.FullPath);

        _duplicateGroups = _duplicateGroups.Where(group =>
                !group.Files.Any(file => string.Equals(file.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        RebuildDuplicateGroups();

        // 子项列表 / 可视化跟着刷新
        var keep = _selectedNode;
        _selectedNode = null;
        SelectNode(keep ?? _root);
        RaiseSeriesChanged();
        RefreshSectionLists();
        OnPropertyChanged(nameof(SelectedMetaText));
        OnPropertyChanged(nameof(CurrentCountText));
        OnPropertyChanged(nameof(DuplicateSummary));
        OnPropertyChanged(nameof(HasDuplicates));
        OnPropertyChanged(nameof(TemporarySummary));
    }

    private static void AdjustAncestors(DiskNode? start, long bytes, int files, int folders)
    {
        var node = start;
        while (node is not null)
        {
            node.SizeBytes = Math.Max(0, node.SizeBytes - bytes);
            node.FileCount = Math.Max(0, node.FileCount - files);
            node.FolderCount = Math.Max(0, node.FolderCount - folders);
            node = node.Parent;
        }
    }

    private static DiskNode? FindNode(DiskNode? root, string fullPath)
    {
        if (root is null) return null;
        if (string.Equals(root.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)) return root;
        if (root.Children is null) return null;
        foreach (var child in root.Children)
        {
            var found = FindNode(child, fullPath);
            if (found is not null) return found;
        }
        return null;
    }

    private static void RemoveFromList(IList<DiskFileEntry> list, string fullPath)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (string.Equals(list[i].FullPath, fullPath, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
        }
    }

    private void RebuildDuplicateGroups()
    {
        DuplicateGroups.Clear();
        foreach (var group in _duplicateGroups) DuplicateGroups.Add(group);
    }

    private void RaiseSeriesChanged()
    {
        OnPropertyChanged(nameof(CurrentSeries));
        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(SelectedPathText));
        OnPropertyChanged(nameof(SelectedMetaText));
        OnPropertyChanged(nameof(BreadcrumbText));
        OnPropertyChanged(nameof(IsPieMode));
        OnPropertyChanged(nameof(IsTreemapMode));
    }

    // ---------------------------------------------------------------- 配置联动

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DiskAnalyzerConfig.DeletePermanently):
                DiskRowActions.Instance.DeletePermanentlyByDefault = Cfg.DeletePermanently;
                OnPropertyChanged(nameof(DeleteModeHint));
                break;
            case nameof(DiskAnalyzerConfig.ConfirmBeforeDelete):
                DiskRowActions.Instance.ConfirmBeforeDelete = Cfg.ConfirmBeforeDelete;
                break;
            case nameof(DiskAnalyzerConfig.ViewMode):
                OnPropertyChanged(nameof(SelectedViewMode));
                OnPropertyChanged(nameof(IsPieMode));
                OnPropertyChanged(nameof(IsTreemapMode));
                break;
            case nameof(DiskAnalyzerConfig.TopFileCount):
            case nameof(DiskAnalyzerConfig.OldFileDays):
                OnPropertyChanged(nameof(SectionHint));
                OnPropertyChanged(nameof(TopFileCountText));
                OnPropertyChanged(nameof(OldFileDaysText));
                break;
            case nameof(DiskAnalyzerConfig.LargeFileMinMb):
                OnPropertyChanged(nameof(LargeFileMinText));
                break;
            case nameof(DiskAnalyzerConfig.MinDuplicateSizeKb):
                OnPropertyChanged(nameof(MinDuplicateSizeText));
                break;
        }
    }

    /// <summary>截图 / 自检模式：不自动扫描。</summary>
    private static bool IsScreenshotMode =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YLT_SHOT")) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YLT_SHOT_TOOL"));

    /// <inheritdoc />
    protected override void OnClosed()
    {
        _scanCts?.Cancel();
        _duplicateCts?.Cancel();
        DiskRowActions.Instance.Status -= OnRowStatus;
        DiskRowActions.Instance.Deleted -= OnRowDeleted;
        _appDataViewModel?.NotifyClosed();
    }

    /// <summary>行动作的状态 → 本工具状态栏（命名方法，才能正确解绑）。</summary>
    private void OnRowStatus(string message) => StatusText = message;
}
