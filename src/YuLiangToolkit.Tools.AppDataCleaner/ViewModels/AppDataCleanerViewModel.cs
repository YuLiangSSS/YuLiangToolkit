using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using YuLiangToolkit.Core.AI;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Tools.AppDataCleaner.Models;
using YuLiangToolkit.Tools.AppDataCleaner.Services;

namespace YuLiangToolkit.Tools.AppDataCleaner.ViewModels;

/// <summary>
/// 「AppData 清理」的 ViewModel：
/// 扫描三个 AppData 根目录 → 列表展示大小 / 修改时间 / 匹配应用 → 勾选后用全局 AI 分析风险 →
/// 分析结果按路径持久化（目标还在就一直保留）→ 勾选删除到回收站。
/// </summary>
public sealed class AppDataCleanerViewModel : ToolViewModelBase
{
    private readonly AppDataAnalysisStore _analysisStore;
    private readonly List<AppDataItem> _allItems = new();
    private CancellationTokenSource? _cts;
    private AppDataItem? _selectedItem;

    public AppDataCleanerViewModel() : this(new AppDataAnalysisStore())
    {
    }

    /// <summary>可注入分析库（自检用临时文件，不碰真实 Data）。</summary>
    public AppDataCleanerViewModel(AppDataAnalysisStore analysisStore) : base(AppDataCleanerConfig.ToolId)
    {
        _analysisStore = analysisStore;
        Cfg = LoadConfig<AppDataCleanerConfig>();

        MinSizeOptions = OptionItem.From(
            (0, "全部大小"), (1, "≥ 1 MB"), (10, "≥ 10 MB"), (50, "≥ 50 MB"), (100, "≥ 100 MB"));

        ScanCommand = new AsyncRelayCommand(_ => ScanAsync(), _ => !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelCurrent(), _ => IsBusy);
        AnalyzeSelectedCommand = new AsyncRelayCommand(_ => AnalyzeSelectedAsync(), _ => !IsBusy);
        AnalyzeUncertainCommand = new AsyncRelayCommand(_ => AnalyzeUncertainAsync(), _ => !IsBusy);
        AnalyzeCurrentCommand = new AsyncRelayCommand(_ => AnalyzeCurrentAsync(), _ => !IsBusy);
        DeleteSelectedCommand = new RelayCommand(_ => DeleteSelected(), _ => !IsBusy);
        SelectAllCommand = new RelayCommand(_ => SetAllSelected(true));
        SelectNoneCommand = new RelayCommand(_ => SetAllSelected(false));
        OpenSelectedCommand = new RelayCommand(_ => OpenSelected());
        OpenLocalAppDataCommand = new RelayCommand(_ => OpenLocalAppData());
        ClearLogCommand = new RelayCommand(_ => ClearLog());

        Cfg.PropertyChanged += OnConfigChanged;
        AiRuntime.ConfigChanged += OnAiConfigChanged;

        RefreshVisible();
        Log("AppData 清理：扫描 %LOCALAPPDATA% / %APPDATA% / LocalLow 的顶层文件与文件夹。");
        Log("删除默认送进回收站；系统保护目录（Microsoft / Packages / Programs 等）禁止删除。");
        Log("AI 分析只上传文件 / 文件夹的名称、路径、大小等元数据，不上传文件内容。");
        StatusText = "就绪：点「扫描 AppData」开始。";

        if ((Cfg.AutoScanOnOpen || ScanAllowedInScreenshot) && (!IsScreenshotMode || ScanAllowedInScreenshot))
        {
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => ScanCommand.Execute(null)));
        }
    }

    // ---------------------------------------------------------------- 配置 / 选项

    /// <summary>工具配置。</summary>
    public AppDataCleanerConfig Cfg { get; }

    /// <summary>大小筛选下拉。</summary>
    public IReadOnlyList<OptionItem<int>> MinSizeOptions { get; }

    /// <summary>当前大小筛选（写配置并立即刷新列表）。</summary>
    public OptionItem<int> SelectedMinSize
    {
        get => OptionItem<int>.Find(MinSizeOptions, Cfg.MinSizeMb) ?? MinSizeOptions[0];
        set
        {
            if (value is null) return;
            if (Cfg.MinSizeMb == value.Value) return;
            Cfg.MinSizeMb = value.Value;
            OnPropertyChanged();
            RefreshVisible();
        }
    }

    /// <summary>搜索词（按名字 / 路径 / 应用过滤）。</summary>
    public string SearchText
    {
        get => Cfg.SearchText;
        set
        {
            var text = value ?? "";
            if (Cfg.SearchText == text) return;
            Cfg.SearchText = text;
            OnPropertyChanged();
            RefreshVisible();
        }
    }

    // ---------------------------------------------------------------- 列表

    /// <summary>扫描到的全部项（排序后进 <see cref="VisibleItems"/>）。</summary>
    public ObservableCollection<AppDataItem> VisibleItems { get; } = new();

    /// <summary>当前选中项（右侧详情）。</summary>
    public AppDataItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!Set(ref _selectedItem, value)) return;
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(SelectedPath));
            OnPropertyChanged(nameof(SelectedMetaText));
            OnPropertyChanged(nameof(SelectedAnalysisTitle));
            OnPropertyChanged(nameof(SelectedAnalysisSummary));
            OnPropertyChanged(nameof(SelectedAnalysisRecommendation));
            OnPropertyChanged(nameof(SelectedAnalysisMeta));
            OnPropertyChanged(nameof(CanDeleteSelected));
            OnPropertyChanged(nameof(SelectedRiskLabel));
            OnPropertyChanged(nameof(SelectedRiskKey));
        }
    }

    /// <summary>是否选中了某一项。</summary>
    public bool HasSelection => SelectedItem is not null;

    /// <summary>选中项标题。</summary>
    public string SelectedTitle => SelectedItem?.Name ?? "在左侧点一行查看详情";

    /// <summary>选中项完整路径。</summary>
    public string SelectedPath => SelectedItem?.Path ?? "";

    /// <summary>选中项元信息。</summary>
    public string SelectedMetaText => SelectedItem is null
        ? ""
        : $"{SelectedItem.RootLabel} · {(SelectedItem.IsDirectory ? "文件夹" : "文件")} · {SelectedItem.SizeText} · 最后修改 {SelectedItem.ModifiedText} · {SelectedItem.AppMatchText}";

    /// <summary>选中项分析标题。</summary>
    public string SelectedAnalysisTitle => SelectedItem?.AnalysisTitle ?? "";

    /// <summary>选中项分析说明。</summary>
    public string SelectedAnalysisSummary => SelectedItem?.AnalysisSummary ?? "";

    /// <summary>选中项建议动作。</summary>
    public string SelectedAnalysisRecommendation => SelectedItem?.AnalysisRecommendation ?? "";

    /// <summary>选中项分析元信息。</summary>
    public string SelectedAnalysisMeta => SelectedItem?.AnalysisMetaText ?? "";

    /// <summary>选中项风险标签。</summary>
    public string SelectedRiskLabel => SelectedItem?.RiskLabel ?? "";

    /// <summary>选中项风险键（XAML 换色）。</summary>
    public string SelectedRiskKey => SelectedItem?.RiskKey ?? "unknown";

    /// <summary>选中项能否删除（系统保护项不能）。</summary>
    public bool CanDeleteSelected => SelectedItem is { IsProtected: false };

    /// <summary>列表里有没有可见项（空状态用）。</summary>
    public bool HasVisibleItems => VisibleItems.Count > 0;

    /// <summary>列表摘要。</summary>
    public string SummaryText
    {        get
        {
            var selected = _allItems.Count(item => item.IsSelected);
            var analyzed = _allItems.Count(item => item.HasAnalysis);
            return $"共 {_allItems.Count} 项 · 已选 {selected} 项 · 合计 {FileSize.Format(_allItems.Sum(item => item.SizeBytes))} · 已有分析 {analyzed} 项";
        }
    }

    /// <summary>AI 状态文案（主页设置 → AI 设置）。</summary>
    public string AiStatusText
    {
        get
        {
            if (!AiRuntime.Config.Enabled) return "AI 未启用：主页设置 → AI 设置";
            if (!AiRuntime.Config.IsToolEnabled(AppDataCleanerConfig.ToolId)) return "本工具的 AI 开关已关闭";
            if (string.IsNullOrWhiteSpace(AiRuntime.GetApiKey())) return "AI 已启用，但还没填 API Key";
            return "AI 已就绪";
        }
    }

    // ---------------------------------------------------------------- 命令

    public AsyncRelayCommand ScanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand AnalyzeSelectedCommand { get; }
    public AsyncRelayCommand AnalyzeUncertainCommand { get; }
    public AsyncRelayCommand AnalyzeCurrentCommand { get; }
    public RelayCommand DeleteSelectedCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand OpenSelectedCommand { get; }
    public RelayCommand OpenLocalAppDataCommand { get; }
    public RelayCommand ClearLogCommand { get; }

    /// <summary>危险操作确认出口（自检可注入「永远确定」）。</summary>
    public Func<string, string, bool> Confirm { get; set; } = static (message, title) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

    // ---------------------------------------------------------------- 扫描

    /// <summary>扫描 AppData（后台统计大小；不修改磁盘）。</summary>
    public async Task ScanAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Progress = 0;
        ProgressText = "0 / 0";
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            StatusText = "正在扫描 AppData…";
            Log("开始扫描 AppData（只读，不修改文件）。");
            var progress = new Progress<AppDataScanProgress>(p =>
            {
                Progress = p.Fraction;
                ProgressText = $"{p.Current} / {p.Total}";
                StatusText = $"正在统计：{p.CurrentName}";
            });

            var items = await AppDataScanner.ScanAsync(Cfg, progress, token);
            token.ThrowIfCancellationRequested();

            foreach (var old in _allItems) old.PropertyChanged -= OnItemPropertyChanged;
            _allItems.Clear();
            foreach (var item in items)
            {
                item.PropertyChanged += OnItemPropertyChanged;
                _allItems.Add(item);
            }
            var removed = _analysisStore.ApplyToItems(_allItems);
            RefreshVisible();

            var analyzed = _allItems.Count(item => item.HasAnalysis);
            StatusText = $"扫描完成：{_allItems.Count} 项，合计 {FileSize.Format(_allItems.Sum(item => item.SizeBytes))}"
                         + (analyzed > 0 ? $"；其中 {analyzed} 项已有分析记录" : "")
                         + (removed > 0 ? $"；已清理 {removed} 条失效分析记录" : "");
            Log(StatusText);
        }
        catch (OperationCanceledException)
        {
            StatusText = "扫描已取消。";
            Log("扫描已取消。");
        }
        catch (Exception ex)
        {
            StatusText = "扫描失败：" + ex.Message;
            Log("扫描失败：" + ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelCurrent()
    {
        try { _cts?.Cancel(); } catch { /* 忽略 */ }
    }

    // ---------------------------------------------------------------- AI 分析

    /// <summary>分析当前勾选的项（系统保护项自动跳过）。</summary>
    public async Task AnalyzeSelectedAsync()
    {
        var selected = VisibleItems.Where(item => item.IsSelected && !item.IsProtected).ToList();
        if (selected.Count == 0)
        {
            StatusText = "先在列表里勾选要分析的项（系统保护项不能选）。";
            return;
        }
        await AnalyzeItemsAsync(selected);
    }

    /// <summary>自动挑选「没分析过 / 风险未知 / 谨慎」的项分析。</summary>
    public async Task AnalyzeUncertainAsync()
    {
        var candidates = _allItems
            .Where(item => !item.IsProtected &&
                           (!item.HasAnalysis ||
                            item.Analysis?.Level is AppDataRiskLevel.Unknown or AppDataRiskLevel.Caution))
            .OrderByDescending(item => item.SizeBytes)
            .Take(30)
            .ToList();
        if (candidates.Count == 0)
        {
            StatusText = "没有需要 AI 分析的项（都已经有明确结论）。";
            return;
        }
        foreach (var item in candidates) item.IsSelected = true;
        await AnalyzeItemsAsync(candidates);
    }

    /// <summary>分析右侧当前选中的一项。</summary>
    private async Task AnalyzeCurrentAsync()
    {
        if (SelectedItem is null || SelectedItem.IsProtected)
        {
            StatusText = "先在左侧选中一个非系统保护项。";
            return;
        }
        SelectedItem.IsSelected = true;
        await AnalyzeItemsAsync(new[] { SelectedItem });
    }

    private async Task AnalyzeItemsAsync(IReadOnlyList<AppDataItem> items)    {
        if (IsBusy) return;
        if (!AiRuntime.IsToolReady(AppDataCleanerConfig.ToolId))
        {
            StatusText = "AI 不可用：" + AiStatusText;
            return;
        }

        IsBusy = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var batchSize = Math.Clamp(Cfg.AiBatchSize, 3, 12);
        var batches = items.Chunk(batchSize).ToList();
        var done = 0;
        var failed = 0;
        try
        {
            Log($"开始 AI 分析：{items.Count} 项，分 {batches.Count} 批（每批最多 {batchSize} 项）。");
            foreach (var batch in batches)
            {
                token.ThrowIfCancellationRequested();
                StatusText = $"正在让 AI 分析第 {done / batchSize + 1} / {batches.Count} 批…";
                var result = await AppDataAiAnalyzer.AnalyzeBatchAsync(batch, Cfg, token);
                if (!result.Ok)
                {
                    failed++;
                    Log("AI 分析失败：" + result.Message);
                    StatusText = result.Message;
                    break;
                }

                foreach (var item in batch)
                {
                    if (result.Analyses.TryGetValue(item.Path, out var analysis))
                        item.Analysis = analysis;
                }
                _analysisStore.Upsert(batch);
                done += batch.Length;
                Progress = (double)done / items.Count;
                Log($"AI 已分析 {done} / {items.Count} 项。");
            }

            StatusText = failed == 0
                ? $"AI 分析完成：{done} 项。分析记录会保留，文件 / 文件夹删掉后自动清理。"
                : $"AI 分析结束：成功 {done} 项，失败 {failed} 批。";
            RefreshVisible();
        }
        catch (OperationCanceledException)
        {
            StatusText = "AI 分析已取消。";
            Log("AI 分析已取消。");
        }
        catch (Exception ex)
        {
            StatusText = "AI 分析失败：" + ex.Message;
            Log("AI 分析失败：" + ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ---------------------------------------------------------------- 删除

    private void DeleteSelected()
    {
        if (IsBusy) return;
        var selected = VisibleItems.Where(item => item.IsSelected && !item.IsProtected).ToList();
        if (selected.Count == 0)
        {
            StatusText = "先在列表里勾选要删除的项（系统保护项不能删）。";
            return;
        }

        if (Cfg.ConfirmBeforeDelete)
        {
            var preview = string.Join("\n", selected.Take(10).Select(item => $"· {item.Name}（{item.SizeText}，{item.RootLabel}）"));
            if (selected.Count > 10) preview += $"\n… 还有 {selected.Count - 10} 项";
            var message = $"要把选中的 {selected.Count} 项送进回收站吗？\n\n{preview}\n\n"
                          + $"合计约 {FileSize.Format(selected.Sum(item => item.SizeBytes))}。\n"
                          + "删除后可以在 Windows 回收站里还原；系统保护目录不会出现在这里。";
            if (!Confirm(message, "删除 AppData 项")) return;
        }

        var ok = 0;
        var failed = 0;
        var deletedPaths = new List<string>();
        foreach (var item in selected)
        {
            if (AppDataDeleter.DeleteToRecycleBin(item.Path, item.IsDirectory, out var error))
            {
                ok++;
                deletedPaths.Add(item.Path);
                _allItems.Remove(item);
                Log($"已删除到回收站：{item.Path}");
            }
            else
            {
                failed++;
                Log($"删除失败：{item.Path}（{error}）");
            }
        }

        _analysisStore.Remove(deletedPaths);
        RefreshVisible();
        StatusText = failed == 0
            ? $"已把 {ok} 项送进回收站（可还原）。"
            : $"删除完成：成功 {ok} 项，失败 {failed} 项（可能正被程序占用）。";
    }

    // ---------------------------------------------------------------- 界面辅助

    private void RefreshVisible()
    {
        var search = (Cfg.SearchText ?? "").Trim();
        var minBytes = Math.Max(0, Cfg.MinSizeMb) * 1024L * 1024L;
        var items = _allItems
            .Where(item => item.IsProtected || item.SizeBytes >= minBytes)
            .Where(item => Cfg.ShowProtectedEntries || !item.IsProtected)
            .Where(item => search.Length == 0
                           || item.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                           || item.Path.Contains(search, StringComparison.OrdinalIgnoreCase)
                           || item.AppName.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.SizeBytes)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var previous = SelectedItem;
        VisibleItems.Clear();
        foreach (var item in items) VisibleItems.Add(item);
        SelectedItem = previous is not null && items.Contains(previous) ? previous : items.FirstOrDefault();
        OnPropertyChanged(nameof(HasVisibleItems));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(AiStatusText));
    }

    private void SetAllSelected(bool selected)
    {
        foreach (var item in VisibleItems)
        {
            if (!item.IsProtected) item.IsSelected = selected;
        }
        OnPropertyChanged(nameof(SummaryText));
    }

    private void OpenSelected()
    {
        if (SelectedItem is null) return;
        if (!AppDataDeleter.OpenInExplorer(SelectedItem.Path))
            StatusText = "打不开这个位置（可能已经被删除）。";
    }

    private void OpenLocalAppData()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!AppDataDeleter.OpenInExplorer(path))
            StatusText = "打不开 LocalAppData：" + path;
    }

    /// <summary>列表项变化：勾选数量 / 右侧 AI 结论跟着刷新。</summary>
    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppDataItem.IsSelected))
        {
            OnPropertyChanged(nameof(SummaryText));
            return;
        }

        if (e.PropertyName is nameof(AppDataItem.Analysis) or nameof(AppDataItem.HasAnalysis))
        {
            OnPropertyChanged(nameof(SummaryText));
            if (ReferenceEquals(SelectedItem, sender))
            {
                OnPropertyChanged(nameof(SelectedAnalysisTitle));
                OnPropertyChanged(nameof(SelectedAnalysisSummary));
                OnPropertyChanged(nameof(SelectedAnalysisRecommendation));
                OnPropertyChanged(nameof(SelectedAnalysisMeta));
                OnPropertyChanged(nameof(SelectedRiskLabel));
                OnPropertyChanged(nameof(SelectedRiskKey));
            }
        }
    }

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {        if (e.PropertyName is nameof(AppDataCleanerConfig.MinSizeMb) or nameof(AppDataCleanerConfig.SearchText)
            or nameof(AppDataCleanerConfig.ShowProtectedEntries))
        {
            RefreshVisible();
        }
        else if (e.PropertyName is nameof(AppDataCleanerConfig.IncludeLocal)
                 or nameof(AppDataCleanerConfig.IncludeRoaming)
                 or nameof(AppDataCleanerConfig.IncludeLocalLow))
        {
            StatusText = "扫描范围已改，点「重新扫描」生效。";
        }
        else if (e.PropertyName is nameof(AppDataCleanerConfig.EnableWebSearch) or nameof(AppDataCleanerConfig.AiBatchSize))
        {
            OnPropertyChanged(nameof(AiStatusText));
        }
    }

    private void OnAiConfigChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(AiStatusText));

    /// <summary>截图冒烟模式（YLT_SHOT）下默认不扫，避免截图卡在统计上。</summary>
    private static bool IsScreenshotMode =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YLT_SHOT"));

    /// <summary>配合 <c>YLT_SCAN_IN_SHOT=1</c> 可以在截图时强制扫描一次做真实验收。</summary>
    private static bool ScanAllowedInScreenshot =>
        Environment.GetEnvironmentVariable("YLT_SCAN_IN_SHOT") == "1";
}
