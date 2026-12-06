using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Shell;

namespace YuLiangToolkit.Tools.PictureViewer.ViewModels;

/// <summary>
/// 「图片连续阅读器」的 ViewModel：只管**设置 / 文件夹 / 页清单 / 界面状态**。
///
/// <para>图片解码、长带排版、滚轮 / 拖拽 / 中键锚点这些必须碰 WPF 视觉树的事情全在
/// <c>Views/PictureViewerView.xaml.cs</c> 里；这里保持无头可测（自检直接 new 出来跑扫描流程）。</para>
/// </summary>
public sealed class PictureViewerViewModel : ToolViewModelBase, IFileLaunchTarget
{
    public PictureViewerViewModel() : base(PictureViewerConfig.ToolId)
    {
        Cfg = LoadConfig<PictureViewerConfig>();

        ModeOptions = OptionItem.From(
            (PictureScrollMode.Vertical, PictureScrollModes.Describe(PictureScrollMode.Vertical)),
            (PictureScrollMode.HorizontalLeftToRight, PictureScrollModes.Describe(PictureScrollMode.HorizontalLeftToRight)),
            (PictureScrollMode.HorizontalRightToLeft, PictureScrollModes.Describe(PictureScrollMode.HorizontalRightToLeft)),
            (PictureScrollMode.SpreadLeftToRight, PictureScrollModes.Describe(PictureScrollMode.SpreadLeftToRight)),
            (PictureScrollMode.SpreadRightToLeft, PictureScrollModes.Describe(PictureScrollMode.SpreadRightToLeft)),
            (PictureScrollMode.SinglePage, PictureScrollModes.Describe(PictureScrollMode.SinglePage)));

        WheelActionOptions = OptionItem.From(
            (PictureWheelAction.TurnPage, "翻页（上一张 / 下一张）"),
            (PictureWheelAction.Zoom, "缩放"));

        OpenFolderCommand = new AsyncRelayCommand(_ => OpenFolderAsync());
        OpenFolderInExplorerCommand = new RelayCommand(_ => OpenFolderInExplorer());
        ToggleSettingsCommand = new RelayCommand(_ =>
        {
            IsRecentVisible = false;
            IsSettingsVisible = !IsSettingsVisible;
        });
        CloseSettingsCommand = new RelayCommand(_ => IsSettingsVisible = false);
        ToggleRecentCommand = new RelayCommand(_ => ToggleRecent());
        ClearRecentCommand = new RelayCommand(_ => ClearRecent());
        OpenRecentCommand = new RelayCommand(p => _ = OpenRecentAsync(p as string));
        ZoomInCommand = new RelayCommand(_ => StepZoom(1));
        ZoomOutCommand = new RelayCommand(_ => StepZoom(-1));

        ApplyModeOverrideFromEnvironment();
        ApplyZoomOverrideFromEnvironment();
        ApplyBorderOverrideFromEnvironment();
        ApplyFullscreenOverrideFromEnvironment();

        // 最近浏览：按当前上限裁剪一次（手改坏配置时不会带出一长串），再把显示列表填好
        Cfg.TrimRecentToLimit();
        RefreshRecentItems();

        // 「主页设置 → 重建配置 / 导入配置」会 NotifyAllPropertiesChanged；循环浏览的开关绑在 VM 上，
        // 要跟着刷新并重建长带 / 翻页视图，否则界面会停在旧状态。
        Cfg.PropertyChanged += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName)) return;
            OnPropertyChanged(nameof(SelectedMode));
            OnPropertyChanged(nameof(ModeHint));
            OnPropertyChanged(nameof(CurrentModeText));
            OnPropertyChanged(nameof(IsPagedMode));
            OnPropertyChanged(nameof(IsContinuousMode));
            OnPropertyChanged(nameof(CanExportPdf));
            OnPropertyChanged(nameof(LoopNavigation));
            OnPropertyChanged(nameof(LoopHint));
            OnPropertyChanged(nameof(CrossAlignmentOptions));
            OnPropertyChanged(nameof(SelectedCrossAlignment));
            OnPropertyChanged(nameof(CrossAlignmentHint));
            ModeChanged?.Invoke(this, EventArgs.Empty);
        };

        // 边框颜色编辑器：三个颜色各一个（R/G/B/A 数字 + 调色板 + 预览都绑它）
        BorderInnerColorEditor = new RgbaColorEditor(Cfg.BorderInnerColor);
        BorderFillColorEditor = new RgbaColorEditor(Cfg.BorderFillColor);
        BorderOuterColorEditor = new RgbaColorEditor(Cfg.BorderOuterColor);
        BorderInnerColorEditor.Changed += (_, _) => SaveBorderColor(ColorPart.Inner);
        BorderFillColorEditor.Changed += (_, _) => SaveBorderColor(ColorPart.Fill);
        BorderOuterColorEditor.Changed += (_, _) => SaveBorderColor(ColorPart.Outer);

        PickInnerBorderColorCommand = new RelayCommand(p => PickBorderColor(ColorPart.Inner, p));
        PickFillColorCommand = new RelayCommand(p => PickBorderColor(ColorPart.Fill, p));
        PickOuterBorderColorCommand = new RelayCommand(p => PickBorderColor(ColorPart.Outer, p));
        ResetSettingsCommand = new RelayCommand(_ => ResetSettings());
        ToggleFullscreenCommand = new RelayCommand(_ => ToggleFullscreen());

        // 排序（长带顺序 / 转 PDF 页序共用）：切方式或切方向都立即重排并通知界面
        ToggleSortDirectionCommand = new RelayCommand(_ => SortDescending = !SortDescending);
        ExportPdfCommand = new AsyncRelayCommand(_ => ExportPdfAsync(), _ => CanExportPdf);

        // IsBusy 变化要刷新「转 PDF」按钮的可用状态（正在导出 / 扫描时不允许再点）
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IsBusy)) OnPropertyChanged(nameof(CanExportPdf));
        };

        // 双击图片启动（文件关联 / 命令行）时，主程序把图片路径放在这里；只生效一次。
        _launchImagePath = PictureFilePathLaunch.PendingImagePath;
        PictureFilePathLaunch.PendingImagePath = null;
        _fileAssociationStatus = PictureFileAssociation.DescribeState();
        OpenDefaultAppsCommand = new RelayCommand(_ => PictureFileAssociation.OpenDefaultAppsSettings());
    }

    // ---------------------------------------------------------------- 配置与选项

    /// <summary>强类型配置（<c>Config\picture-viewer\config.json</c>）。</summary>
    public PictureViewerConfig Cfg { get; }

    /// <summary>六种阅读方式的选项（工具条只显示当前方式，切换在设置面板里）。</summary>
    public IReadOnlyList<OptionItem<PictureScrollMode>> ModeOptions { get; }

    /// <summary>翻页模式下滚轮做什么的选项。</summary>
    public IReadOnlyList<OptionItem<PictureWheelAction>> WheelActionOptions { get; }

    /// <summary>下拉框的桥接属性：一改就写进配置，并通知界面重建长带 / 翻页视图（保持位置）。</summary>
    public OptionItem<PictureScrollMode> SelectedMode
    {
        get => OptionItem<PictureScrollMode>.Find(ModeOptions, Cfg.ScrollModeEffective) ?? ModeOptions[0];
        set
        {
            if (value is null || value.Value == Cfg.ScrollModeEffective) return;
            Cfg.ScrollMode = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ModeHint));
            OnPropertyChanged(nameof(CurrentModeText));
            OnPropertyChanged(nameof(IsPagedMode));
            OnPropertyChanged(nameof(IsContinuousMode));
            OnPropertyChanged(nameof(CrossAlignmentOptions));
            OnPropertyChanged(nameof(SelectedCrossAlignment));
            OnPropertyChanged(nameof(CrossAlignmentHint));
            OnPropertyChanged(nameof(CanExportPdf));   // 「转 PDF」只在纵向可用，切方式要刷新按钮
            ModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>翻页模式滚轮动作（存配置，改一下立即生效）。</summary>
    public OptionItem<PictureWheelAction> SelectedWheelAction
    {
        get => OptionItem<PictureWheelAction>.Find(WheelActionOptions, Cfg.PagedWheelEffective) ?? WheelActionOptions[0];
        set
        {
            if (value is null || value.Value == Cfg.PagedWheelEffective) return;
            Cfg.PagedWheel = value.Value;
            OnPropertyChanged();
        }
    }

    /// <summary>工具条上「阅读方式」按钮显示的文字（当前方式）。</summary>
    public string CurrentModeText => PictureScrollModes.Describe(Cfg.ScrollModeEffective);

    /// <summary>当前方式是翻页 / 单张类（设置面板据此显示「翻页设置」那一块）。</summary>
    public bool IsPagedMode => PictureScrollModes.IsPaged(Cfg.ScrollModeEffective);

    /// <summary>当前阅读方式的一句说明。</summary>
    public string ModeHint => PictureScrollModes.Hint(Cfg.ScrollModeEffective);

    // ---------------------------------------------------------------- 缩放

    /// <summary>
    /// 工具条上那个百分比输入框的文字（默认「100%」）。
    /// 输入 25 ~ 800 的数字（带不带 % 都行）按回车 / 离开输入框生效；非法输入会还原成当前值。
    /// </summary>
    public string ZoomText
    {
        get => $"{Cfg.ZoomPercentEffective}%";
        set
        {
            var text = (value ?? "").Trim().TrimEnd('%', '％').Trim();
            if (!int.TryParse(text, out var percent))
            {
                OnPropertyChanged();   // 输入不合法：把框里的字还原
                return;
            }

            SetZoomPercent(percent);
        }
    }

    private void SetZoomPercent(int percent)
    {
        var effective = PictureScrollMath.EffectiveZoomPercent(percent);
        if (effective == Cfg.ZoomPercentEffective)
        {
            OnPropertyChanged(nameof(ZoomText));
            return;
        }

        Cfg.ZoomPercent = effective;
        OnPropertyChanged(nameof(ZoomText));
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StepZoom(int steps) => SetZoomPercent(PictureScrollMath.StepZoomPercent(Cfg.ZoomPercentEffective, steps));

    /// <summary>连续滚动 / 双页模式下相邻图片之间的间距（像素，0 ~ 64，默认 0）。改一下立刻重排并写配置。</summary>
    public int PageGapPixels
    {
        get => Cfg.PageGapEffective;
        set
        {
            var clamped = Math.Clamp(value, PictureViewerConfig.MinPageGapPixels, PictureViewerConfig.MaxPageGapPixels);
            if (clamped == Cfg.PageGapEffective) return;

            Cfg.PageGapPixels = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PageGapText));
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string PageGapText => $"{PageGapPixels} px";

    private static readonly OptionItem<PictureCrossAlignment>[] VerticalCrossAlignmentOptions = OptionItem.From(
        (PictureCrossAlignment.Start, "靠左"),
        (PictureCrossAlignment.Center, "居中（默认）"),
        (PictureCrossAlignment.End, "靠右"));

    private static readonly OptionItem<PictureCrossAlignment>[] HorizontalCrossAlignmentOptions = OptionItem.From(
        (PictureCrossAlignment.Start, "靠上"),
        (PictureCrossAlignment.Center, "居中（默认）"),
        (PictureCrossAlignment.End, "靠下"));

    /// <summary>跨轴对齐选项：纵向滚动给「靠左 / 居中 / 靠右」，横向滚动给「靠上 / 居中 / 靠下」。</summary>
    public IReadOnlyList<OptionItem<PictureCrossAlignment>> CrossAlignmentOptions
        => PictureScrollModes.IsHorizontal(Cfg.ScrollModeEffective)
            ? HorizontalCrossAlignmentOptions
            : VerticalCrossAlignmentOptions;

    /// <summary>当前跨轴对齐（默认居中）；改一下立即重排并写配置。</summary>
    public OptionItem<PictureCrossAlignment> SelectedCrossAlignment
    {
        get => OptionItem<PictureCrossAlignment>.Find(CrossAlignmentOptions, Cfg.CrossAlignmentEffective)
               ?? CrossAlignmentOptions[1];
        set
        {
            if (value is null || value.Value == Cfg.CrossAlignmentEffective) return;
            Cfg.CrossAlignment = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CrossAlignmentHint));
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>跨轴对齐的说明文字（随阅读方式变）。</summary>
    public string CrossAlignmentHint => PictureScrollModes.IsHorizontal(Cfg.ScrollModeEffective)
        ? "横向滚动时，小图片 / 缩小后的图片在上下方向的位置；默认居中"
        : "纵向滚动时，小图片 / 缩小后的图片在左右方向的位置；默认居中";

    /// <summary>当前是不是连续滚动模式（跨轴对齐只对这一类有意义）。</summary>
    public bool IsContinuousMode => !IsPagedMode;

    /// <summary>
    /// 循环浏览（默认开）：连续滚动最后一张后接第一张；翻页 / 单页到最后一张再翻回第一张，反向同理。
    /// 改一下立即重建长带 / 翻页视图并写配置。
    /// </summary>
    public bool LoopNavigation
    {
        get => Cfg.LoopEnabled;
        set
        {
            if (value == Cfg.LoopEnabled) return;
            Cfg.LoopEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LoopHint));
            ModeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>循环浏览的说明文案（设置面板里一行小字）。</summary>
    public string LoopHint => Cfg.LoopEnabled
        ? "开启：连续滚动到底接第一张，翻页 / 单页最后一张的下一张是第一张，反向也可以一直翻"
        : "关闭：滚到 / 翻到最后一张就停住，不能首尾相接";

    // ---------------------------------------------------------------- 页清单

    private IReadOnlyList<PicturePage> _pages = Array.Empty<PicturePage>();

    /// <summary>当前文件夹按页序排好的图片（界面据此搭长带）。</summary>
    public IReadOnlyList<PicturePage> Pages
    {
        get => _pages;
        private set
        {
            _pages = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPages));
            OnPropertyChanged(nameof(ImageCountText));
        }
    }

    /// <summary>有没有图片（决定显示空状态还是长带）。</summary>
    public bool HasPages => _pages.Count > 0;

    private string _folderPath = "";

    /// <summary>当前打开的文件夹（空串 = 还没打开）。只用于界面展示与「上次文件夹」。</summary>
    public string FolderPath
    {
        get => _folderPath;
        private set
        {
            _folderPath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FolderName));
            OnPropertyChanged(nameof(FolderPathText));
            OnPropertyChanged(nameof(HasFolder));
            OnPropertyChanged(nameof(ImageCountText));
        }
    }

    /// <summary>文件夹名（标题 / 状态文案用）。</summary>
    public string FolderName => string.IsNullOrWhiteSpace(_folderPath)
        ? ""
        : Path.GetFileName(_folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    /// <summary>工具条第二行的路径文本。</summary>
    public string FolderPathText => string.IsNullOrWhiteSpace(_folderPath) ? "还没有打开文件夹" : _folderPath;

    /// <summary>当前有没有打开文件夹（路径那一行能不能点）。</summary>
    public bool HasFolder => !string.IsNullOrWhiteSpace(_folderPath);

    /// <summary>工具条第一行：张数 + 文件夹名。</summary>
    public string ImageCountText => _pages.Count == 0
        ? "图片连续阅读器"
        : $"{_pages.Count} 张图片 · {FolderName}";

    // ---------------------------------------------------------------- 排序（长带 / 转 PDF 顺序共用）

    /// <summary>排序方式的选项（下拉框；切换后长带立即重排，转 PDF 也按这个顺序）。</summary>
    public IReadOnlyList<OptionItem<PictureSortMode>> SortOptions { get; } = OptionItem.From(
        (PictureSortMode.PageOrder, PictureSortModes.Describe(PictureSortMode.PageOrder)),
        (PictureSortMode.Name, PictureSortModes.Describe(PictureSortMode.Name)),
        (PictureSortMode.ModifiedTime, PictureSortModes.Describe(PictureSortMode.ModifiedTime)),
        (PictureSortMode.FileSize, PictureSortModes.Describe(PictureSortMode.FileSize)));

    /// <summary>当前排序方式（存配置；改动立即重排页清单）。</summary>
    public OptionItem<PictureSortMode> SelectedSortMode
    {
        get => OptionItem<PictureSortMode>.Find(SortOptions, Cfg.SortModeEffective) ?? SortOptions[0];
        set
        {
            if (value is null || value.Value == Cfg.SortModeEffective) return;
            Cfg.SortMode = value.Value;
            OnPropertyChanged();
            ApplySort();
        }
    }

    /// <summary>排序方向：false = 正序（默认），true = 逆序。改动立即重排页清单。</summary>
    public bool SortDescending
    {
        get => Cfg.SortDescending;
        set
        {
            if (Cfg.SortDescending == value) return;
            Cfg.SortDescending = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SortDirectionGlyph));
            OnPropertyChanged(nameof(SortDirectionTooltip));
            ApplySort();
        }
    }

    /// <summary>方向按钮的箭头（↓ = 正序，↑ = 逆序）。</summary>
    public string SortDirectionGlyph => Cfg.SortDescending ? "↑" : "↓";

    /// <summary>方向按钮的说明。</summary>
    public string SortDirectionTooltip => Cfg.SortDescending
        ? "当前逆序（新→旧 / 大→小 / Z→A），点一下切回正序"
        : "当前正序（旧→新 / 小→大 / A→Z），点一下变成逆序";

    public RelayCommand ToggleSortDirectionCommand { get; }

    /// <summary>按当前排序配置重排页清单并通知界面重建长带（顺序 = 转出 PDF 的页序）。</summary>
    private void ApplySort()
    {
        if (_pages.Count == 0) return;
        Pages = SortPages(_pages);
        PagesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按配置排序一份页清单（文件信息一次批量读取：修改时间 / 大小）。</summary>
    private List<PicturePage> SortPages(IReadOnlyList<PicturePage> pages)
        => PictureSorter.Sort(pages, Cfg.SortModeEffective, Cfg.SortDescending, ReadSortInfo);

    /// <summary>读一个文件的排序信息（修改时间 + 大小）；读不到返回 null（该页永远排最后）。</summary>
    private static PictureSortInfo? ReadSortInfo(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new PictureSortInfo(info.LastWriteTimeUtc, info.Length) : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- 一键转 PDF

    /// <summary>
    /// 保存 PDF 的对话框。由界面在 Loaded 时注入（真实实现是 <c>SaveFileDialog</c>，参数 = 建议文件名）；
    /// 无头自检可以换成「直接返回一个临时路径」，不弹窗。
    /// </summary>
    public Func<string, string?>? PdfSavePicker { get; set; }

    /// <summary>「转 PDF」命令（工具条按钮）。</summary>
    public AsyncRelayCommand ExportPdfCommand { get; }

    /// <summary>能不能转 PDF：有图、当前是「纵向 上→下」阅读方式、且没在忙别的。</summary>
    public bool CanExportPdf
        => HasPages && Cfg.ScrollModeEffective == PictureScrollMode.Vertical && !IsBusy;

    /// <summary>按当前排序把图片逐张导出成一个 PDF（一张一页，页面尺寸 = 图片像素）。</summary>
    private async Task ExportPdfAsync()
    {
        var pages = _pages;
        if (pages.Count == 0)
        {
            StatusText = "先打开一个图片文件夹再转 PDF";
            return;
        }

        var path = PdfSavePicker?.Invoke(FolderName);
        if (string.IsNullOrWhiteSpace(path)) return;   // 用户取消了对话框

        IsBusy = true;
        Progress = 0;
        ProgressText = "";
        StatusText = $"正在生成 PDF（{pages.Count} 页）…";
        Log($"开始转 PDF：{pages.Count} 张图片 → {path}");

        try
        {
            await Task.Run(() => PicturePdfExport.Build(pages, path, (done, total) =>
            {
                Ui(() =>
                {
                    Progress = total > 0 ? (double)done / total : 0;
                    ProgressText = $"正在写入 PDF {done} / {total}";
                });
            }));

            Log($"PDF 导出完成（{pages.Count} 页）");
            StatusText = $"已导出 PDF（{pages.Count} 页）· {path}";

            // 导出完顺手在资源管理器里打开所在文件夹（自检把 FolderOpener 换掉，不会真弹）
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                try { _ = FolderOpener?.Invoke(folder) ?? LaunchExplorer(folder); }
                catch { /* 打不开文件夹不影响导出结果 */ }
            }
        }
        catch (Exception ex)
        {
            StatusText = $"导出 PDF 失败：{ex.Message}";
            Log($"[PDF 导出失败] {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            Progress = 1;
            ProgressText = "";
        }
    }

    // ---------------------------------------------------------------- 界面状态

    private bool _isSettingsVisible;

    /// <summary>设置面板是否展开。</summary>
    public bool IsSettingsVisible
    {
        get => _isSettingsVisible;
        set => Set(ref _isSettingsVisible, value);
    }

    // ---------------------------------------------------------------- 最近浏览

    private bool _isRecentVisible;

    /// <summary>「最近浏览」面板是否展开。</summary>
    public bool IsRecentVisible
    {
        get => _isRecentVisible;
        set => Set(ref _isRecentVisible, value);
    }

    /// <summary>最近浏览面板里的行（新 → 旧；显示名 + 路径）。</summary>
    public ObservableCollection<PictureRecentDisplayItem> RecentItems { get; } = new();

    /// <summary>有没有最近浏览记录（空状态文字用）。</summary>
    public bool HasRecentItems => RecentItems.Count > 0;

    /// <summary>最近浏览面板的空状态文字（上限 0 时说明为什么不记录）。</summary>
    public string RecentEmptyText => Cfg.RecentLimitEffective == 0
        ? "最近浏览上限是 0（不记录）。到 ⚙ 设置 → 最近浏览 里调大即可。"
        : "还没有最近浏览记录。打开一个文件夹后会自动记在这里。";

    /// <summary>设置面板里「最近浏览」的说明文字。</summary>
    public string RecentSectionHint =>
        "工具条「🕘 最近」最多记多少个打开过的文件夹：0 ~ 100，0 = 不记录并清空列表；默认 50。";

    /// <summary>上限的数字显示（设置面板 / 滑块右边）。</summary>
    public string RecentLimitText => Cfg.RecentLimitEffective == 0 ? "不记录" : $"{Cfg.RecentLimitEffective} 条";

    /// <summary>
    /// 「最近浏览」上限（0 ~ 100，默认 50）。改小会立刻把多余的老记录裁掉；改成 0 = 不记录并清空列表。
    /// </summary>
    public int RecentLimit
    {
        get => Cfg.RecentLimitEffective;
        set
        {
            var clamped = Math.Clamp(value, 0, PictureViewerConfig.MaxRecentLimit);
            Cfg.RecentLimit = clamped;
            Cfg.TrimRecentToLimit();
            OnPropertyChanged();
            OnPropertyChanged(nameof(RecentLimitText));
            RefreshRecentItems();
        }
    }

    public RelayCommand ToggleRecentCommand { get; }
    public RelayCommand ClearRecentCommand { get; }
    public RelayCommand OpenRecentCommand { get; }

    /// <summary>展开 / 收起「最近浏览」面板；展开前重新读一次配置（可能在别处被改过）。</summary>
    public void ToggleRecent()
    {
        if (!IsRecentVisible)
        {
            Cfg.TrimRecentToLimit();
            RefreshRecentItems();
            IsSettingsVisible = false;   // 两个右侧浮层别叠在一起
        }
        IsRecentVisible = !IsRecentVisible;
    }

    /// <summary>清空最近浏览记录（不会删本地文件夹）。</summary>
    public void ClearRecent()
    {
        Cfg.ClearRecent();
        RefreshRecentItems();
        StatusText = "已清空最近浏览";
    }

    /// <summary>点最近浏览里的一条：文件夹还在就打开它；已经不在了就移除并提示。</summary>
    public async Task OpenRecentAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        if (!Directory.Exists(path))
        {
            Cfg.RemoveRecent(path);
            RefreshRecentItems();
            StatusText = $"最近打开过的文件夹已经不在了：{path}";
            return;
        }

        await LoadFolderAsync(path);
    }

    /// <summary>按配置里的记录重建显示列表（新 → 旧）。</summary>
    public void RefreshRecentItems()
    {
        RecentItems.Clear();

        foreach (var entry in Cfg.RecentEntries ?? new List<PictureRecentEntry>())
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Path)) continue;

            var path = entry.Path;
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name)) name = path;
            RecentItems.Add(new PictureRecentDisplayItem(path, name, path));
        }

        OnPropertyChanged(nameof(HasRecentItems));
        OnPropertyChanged(nameof(RecentEmptyText));
    }

    private void RememberFolderInRecent(string folder)
    {
        Cfg.RememberRecent(folder);
        RefreshRecentItems();
    }

    /// <summary>页清单变了（界面重建长带）。</summary>
    public event EventHandler? PagesChanged;

    /// <summary>滚动方式变了（界面重建长带并尽量停在原来的位置）。</summary>
    public event EventHandler? ModeChanged;

    /// <summary>排版参数（页间距）变了：界面按当前阅读位置重排，不重新加载图片。</summary>
    public event EventHandler? LayoutChanged;

    /// <summary>缩放变了（界面重新排版，并尽量保持画面中心不动）。</summary>
    public event EventHandler? ZoomChanged;

    /// <summary>
    /// 选文件夹的对话框。由界面在 Loaded 时注入（真实实现是 <c>OpenFolderDialog</c>）；
    /// 无头自检可以换成「直接返回一个临时目录」，不弹窗。
    /// </summary>
    public Func<string?>? FolderPicker { get; set; }

    // ---------------------------------------------------------------- 命令

    /// <summary>打开文件夹（Ctrl+O 也走它）。</summary>
    public AsyncRelayCommand OpenFolderCommand { get; }

    /// <summary>点工具条上的文件夹路径 → 在资源管理器里打开这个文件夹。</summary>
    public RelayCommand OpenFolderInExplorerCommand { get; }

    /// <summary>展开 / 收起设置面板。</summary>
    public RelayCommand ToggleSettingsCommand { get; }

    /// <summary>收起设置面板。</summary>
    public RelayCommand CloseSettingsCommand { get; }

    /// <summary>放大 10%（工具条右侧放大镜 +）。</summary>
    public RelayCommand ZoomInCommand { get; }

    /// <summary>缩小 10%（工具条右侧放大镜 −）。</summary>
    public RelayCommand ZoomOutCommand { get; }

    /// <summary>打开 Windows「默认应用」设置（文件关联的最后一步只能由用户确认）。</summary>
    public RelayCommand OpenDefaultAppsCommand { get; }

    // ---------------------------------------------------------------- 加载

    /// <summary>弹文件夹对话框 → 加载。取消对话框时什么都不做。</summary>
    public async Task OpenFolderAsync()
    {
        var folder = FolderPicker?.Invoke();
        if (!string.IsNullOrWhiteSpace(folder)) await LoadFolderAsync(folder);
    }

    /// <summary>
    /// 在资源管理器里打开当前文件夹。自检可以把 <see cref="FolderOpener"/> 换掉，
    /// 不真的弹资源管理器，只断言传进来的目录对不对。
    /// </summary>
    public Func<string, bool>? FolderOpener { get; set; }

    /// <summary>点工具条上的路径：打开当前文件夹；目录已经不在时把状态文字改成提示。</summary>
    private void OpenFolderInExplorer()
    {
        if (string.IsNullOrWhiteSpace(_folderPath)) return;

        var folder = _folderPath;
        try
        {
            var opened = FolderOpener?.Invoke(folder) ?? LaunchExplorer(folder);
            if (!opened) StatusText = $"打开文件夹失败：目录可能已经不在了 —— {folder}";
        }
        catch (Exception ex)
        {
            StatusText = $"打开文件夹失败：{ex.Message}";
        }
    }

    private static bool LaunchExplorer(string folder)
    {
        if (!Directory.Exists(folder)) return false;

        Process.Start(new ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true,
        });
        return true;
    }

    /// <summary>
    /// 加载一个文件夹：后台读图片尺寸（只读文件头，不进内存），完成后换掉页清单并通知界面重建。
    /// 传进来的目录不存在 / 里面没图片时不会抛异常，只把状态文字改成提示。
    /// </summary>
    /// <param name="preferredImagePath">
    /// 可选：双击 / 命令行指定要打开的那张图（不区分大小写）。加载完界面会**自动跳到它所在位置**；
    /// 找不到（例如文件刚被删）就停在文件夹开头。
    /// </param>
    public async Task LoadFolderAsync(string folder, string? preferredImagePath = null)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;

        var full = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(full);
        if (string.IsNullOrEmpty(name)) name = full;

        _launchTargetFound = false;

        IsBusy = true;
        Progress = 0;
        ProgressText = "正在读取图片信息…";
        StatusText = $"正在扫描「{name}」…";

        try
        {
            var pages = await Task.Run(() => PictureScanner.ScanFolder(full, (done, total) =>
            {
                Ui(() =>
                {
                    Progress = total > 0 ? (double)done / total : 0;
                    ProgressText = $"正在读取图片信息 {done} / {total}";
                });
            }));

            Pages = SortPages(pages);
            FolderPath = pages.Count > 0 ? full : "";
            if (pages.Count > 0 && Cfg.LastFolder != full) Cfg.LastFolder = full;
            if (pages.Count > 0)
            {
                RememberFolderInRecent(full);
                IsRecentVisible = false;   // 正常打开后收起列表（从列表里点开的也一样）
            }

            _pendingPageIndex = FindPageIndex(pages, preferredImagePath);
            _launchTargetFound = _pendingPageIndex is not null;
            StatusText = pages.Count == 0
                ? $"「{name}」里没有找到图片（支持 jpg / jpeg / png / bmp / gif / webp / tif / tiff）"
                : $"已加载「{name}」共 {pages.Count} 张 · {PictureScrollModes.Describe(Cfg.ScrollModeEffective)}";
            if (_pendingPageIndex is { } target && pages.Count > 0)
                StatusText += $" · 已定位到第 {target + 1} 张";
        }
        catch (Exception ex)
        {
            Pages = Array.Empty<PicturePage>();
            FolderPath = "";
            _pendingPageIndex = null;
            _launchTargetFound = false;
            StatusText = $"读取「{name}」失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            Progress = 1;
            ProgressText = "";
            PagesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>页清单里找指定图片（完整路径、不区分大小写）；找不到返回 null。</summary>
    private static int? FindPageIndex(IReadOnlyList<PicturePage> pages, string? preferredImagePath)
    {
        if (string.IsNullOrWhiteSpace(preferredImagePath) || pages.Count == 0) return null;

        try
        {
            var target = Path.GetFullPath(preferredImagePath.Trim().Trim('"'));
            for (var i = 0; i < pages.Count; i++)
            {
                if (string.Equals(pages[i].FilePath, target, StringComparison.OrdinalIgnoreCase)) return i;
            }
        }
        catch { /* 路径不合法就当没指定 */ }

        return null;
    }

    /// <summary>
    /// 双击图片启动时：取走主程序放下的图片路径，加载它所在文件夹并记住要定位的那一张。
    /// 没传图片就什么都不做。
    /// </summary>
    public async Task LoadLaunchImageAsync()
    {
        if (string.IsNullOrWhiteSpace(_launchImagePath)) return;

        var path = _launchImagePath;
        _launchImagePath = null;

        string? folder;
        try { folder = Path.GetDirectoryName(Path.GetFullPath(path.Trim().Trim('"'))); }
        catch { folder = null; }

        if (string.IsNullOrWhiteSpace(folder))
        {
            StatusText = $"无法识别要打开的图片路径：{path}";
            return;
        }

        await LoadFolderAsync(folder, path);
        // _pendingPageIndex 可能已经被界面在 PagesChanged 里取走（取一次就清空），所以用 _launchTargetFound 判断
        if (!_launchTargetFound)
            StatusText = $"已加载「{Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}」，但没找到刚才那张图，已停在开头。";
    }

    /// <summary>
    /// 「打开方式」把图片交给本工具：打开它所在的文件夹并定位到这一张。
    /// 容错（文件/目录不存在只改状态文字），不抛给主程序。
    /// </summary>
    public void OpenLaunchedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        string folder;
        string full;
        try
        {
            full = Path.GetFullPath(path.Trim().Trim('"'));
            folder = Path.GetDirectoryName(full) ?? "";
        }
        catch (Exception ex)
        {
            StatusText = $"无法识别要打开的图片路径：{ex.Message}";
            return;
        }

        // 后缀守卫：不是本工具支持的图片就别往下走，免得把 .txt / .exe 之类当成图片去扫文件夹
        if (!PictureScanner.IsImageFile(full))
        {
            var name = Path.GetFileName(full);
            StatusText = $"「{(string.IsNullOrEmpty(name) ? full : name)}」不是支持的图片（支持 {SupportedImageExtensionText}）";
            return;
        }

        if (!File.Exists(full) || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusText = $"文件不存在或已被移走：{full}";
            return;
        }

        // 和双击图片启动同一个入口：加载文件夹后界面会定位到 preferredImagePath
        _ = LoadLaunchFromPathAsync(folder, full);
    }

    private async Task LoadLaunchFromPathAsync(string folder, string imagePath)
    {
        await LoadFolderAsync(folder, imagePath);
        if (!_launchTargetFound)
        {
            StatusText = $"已加载「{Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}」，"
                         + "但没找到刚才那张图，已停在开头。";
        }
    }

    /// <summary>本工具支持的图片后缀说明（由 <see cref="PictureScanner.Extensions"/> 生成，提示文案用）。</summary>
    private static string SupportedImageExtensionText
        => string.Join(" / ", PictureScanner.Extensions.Select(extension => extension.TrimStart('.')));

    /// <summary>
    /// 拖放接入：这个路径能不能被本工具接收 —— 文件夹（直接打开）或支持的图片文件（打开并定位到这一张）返回 true；
    /// 其它类型 / 不存在 / 空值一律 false（拖放时光标显示禁止）。路径非法时吞掉异常、当不能收。
    /// </summary>
    public bool CanAcceptDrop(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            var full = Path.GetFullPath(path.Trim().Trim('"'));
            if (Directory.Exists(full)) return true;
            return File.Exists(full) && PictureScanner.IsImageFile(full);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 拖放接入：打开一个拖进来的路径。
    /// 文件夹 → 直接加载（不指定要定位的那张）；图片 → 复用 <see cref="OpenLaunchedFile"/> 那条链路：
    /// 加载它所在的文件夹并把「待定位页」交给界面（连续滚动滚到这张、翻页 / 单页翻到这一张）。
    /// 不支持的路径只改状态文字提示，不会误开。
    /// </summary>
    public void OpenDroppedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception ex)
        {
            StatusText = $"无法识别拖进来的路径：{ex.Message}";
            return;
        }

        if (Directory.Exists(full))
        {
            _ = LoadFolderAsync(full);
            return;
        }

        if (PictureScanner.IsImageFile(full))
        {
            OpenLaunchedFile(full);
            return;
        }

        var name = Path.GetFileName(full);
        StatusText = $"「{(string.IsNullOrEmpty(name) ? full : name)}」不是支持的图片（支持 {SupportedImageExtensionText}）";
    }

    /// <summary>界面取走「加载后要定位到第几张」（取一次就清空，避免每次重建都跳回去）。</summary>
    public int? ConsumePendingPageIndex()
    {
        var index = _pendingPageIndex;
        _pendingPageIndex = null;
        return index;
    }

    /// <summary>
    /// 开发 / 截图用：<c>YLT_PICTURE_DEMO=1</c> 时在 <c>Data\picture-viewer\demo\</c> 生成演示图片并加载。
    /// 必须在界面线程调用（生成图片要用 WPF 渲染管线）。
    /// </summary>
    public async Task TryStartDemoAsync()
    {
        if (!IsEnvironmentOn("YLT_PICTURE_DEMO")) return;

        try
        {
            var demoDirectory = Path.Combine(Storage.Directory, "demo");
            Directory.CreateDirectory(demoDirectory);
            PictureDemoData.Ensure(demoDirectory);
            await LoadFolderAsync(demoDirectory);
        }
        catch (Exception ex)
        {
            StatusText = $"演示图片生成失败：{ex.Message}";
        }
    }

    // ---------------------------------------------------------------- 双击图片打开 / 文件关联

    private string? _launchImagePath;
    private bool _launchTargetFound;
    private int? _pendingPageIndex;
    private bool? _fileAssociationEnabled;
    private string _fileAssociationStatus = "";

    /// <summary>这次创建 ViewModel 时是不是带着「要打开的图片」（主程序从命令行取到的）。</summary>
    public bool HasLaunchImage => !string.IsNullOrWhiteSpace(_launchImagePath);

    /// <summary>是否已把图片后缀登记到本工具（读注册表；带缓存）。</summary>
    public bool IsFileAssociationEnabled
    {
        get
        {
            _fileAssociationEnabled ??= PictureFileAssociation.IsRegistered();
            return _fileAssociationEnabled.Value;
        }
        set
        {
            var current = IsFileAssociationEnabled;
            if (value == current) return;

            var result = value ? PictureFileAssociation.Register() : PictureFileAssociation.Unregister();
            _fileAssociationStatus = result.Message;
            OnPropertyChanged(nameof(FileAssociationStatus));

            if (!result.Success)
            {
                // 失败时勾选状态保持原样（比如注册表被策略锁住）
                OnPropertyChanged();
                return;
            }

            _fileAssociationEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>文件关联区的状态说明（已关联多少个后缀 / 需不需要去系统里确认默认程序）。</summary>
    public string FileAssociationStatus => _fileAssociationStatus;

    // ---------------------------------------------------------------- 图片边框

    private enum ColorPart
    {
        Inner,
        Fill,
        Outer,
    }

    /// <summary>边框设置变了（颜色 / 粗细 / 开关）→ 界面重排长带或重画翻页视图。</summary>
    public event EventHandler? BorderChanged;

    /// <summary>开发 / 截图用的临时边框覆盖（<c>YLT_PICTURE_BORDER=demo|off</c>；只影响显示，不写配置）。</summary>
    public PictureBorderStyle? BorderStyleOverride { get; private set; }

    /// <summary>当前生效的边框样式（配置值；截图钩子可能临时覆盖）。</summary>
    public PictureBorderStyle BorderStyle => BorderStyleOverride ?? Cfg.BorderStyle;

    /// <summary>内边框颜色编辑器（R/G/B/A 四个数字 + 调色板 + 预览）。</summary>
    public RgbaColorEditor BorderInnerColorEditor { get; }

    /// <summary>填充颜色编辑器。</summary>
    public RgbaColorEditor BorderFillColorEditor { get; }

    /// <summary>外边框颜色编辑器。</summary>
    public RgbaColorEditor BorderOuterColorEditor { get; }

    /// <summary>调色板预设颜色（ARGB）。点一下会填进对应颜色，A 也可以被预设改动（透明色）。</summary>
    public IReadOnlyList<string> BorderPalette { get; } = new[]
    {
        "#FFFFFFFF", "#FF000000", "#FF6B7280", "#FFEF4444", "#FFF97316", "#FFFACC15",
        "#FF22C55E", "#FF06B6D4", "#FF3B82F6", "#FFA855F7", "#FFEC4899", "#00000000",
    };

    /// <summary>单实例模式（启动级：关掉后下次启动就是多开；当前窗口不受影响）。</summary>
    public bool SingleInstanceEnabled
    {
        get => Cfg.SingleInstanceEnabled;
        set
        {
            if (value == Cfg.SingleInstanceEnabled) return;
            Cfg.SingleInstanceEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>是否显示图片边框。</summary>
    public bool BorderEnabled
    {
        get => Cfg.BorderEnabled;
        set
        {
            if (value == Cfg.BorderEnabled) return;
            Cfg.BorderEnabled = value;
            OnPropertyChanged();
            BorderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>内边框粗细（0 ~ 32）。</summary>
    public int BorderInnerSize
    {
        get => PictureBorderStyle.ClampBorder(Cfg.BorderInnerSize);
        set
        {
            var clamped = PictureBorderStyle.ClampBorder(value);
            if (clamped == Cfg.BorderInnerSize) return;
            Cfg.BorderInnerSize = clamped;
            OnPropertyChanged();
            BorderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>填充宽度（0 ~ 128）。</summary>
    public int BorderFillSize
    {
        get => PictureBorderStyle.ClampFill(Cfg.BorderFillSize);
        set
        {
            var clamped = PictureBorderStyle.ClampFill(value);
            if (clamped == Cfg.BorderFillSize) return;
            Cfg.BorderFillSize = clamped;
            OnPropertyChanged();
            BorderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>外边框粗细（0 ~ 32）。</summary>
    public int BorderOuterSize
    {
        get => PictureBorderStyle.ClampBorder(Cfg.BorderOuterSize);
        set
        {
            var clamped = PictureBorderStyle.ClampBorder(value);
            if (clamped == Cfg.BorderOuterSize) return;
            Cfg.BorderOuterSize = clamped;
            OnPropertyChanged();
            BorderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>内边框调色板。</summary>
    public RelayCommand PickInnerBorderColorCommand { get; }

    /// <summary>填充调色板。</summary>
    public RelayCommand PickFillColorCommand { get; }

    /// <summary>外边框调色板。</summary>
    public RelayCommand PickOuterBorderColorCommand { get; }

    /// <summary>恢复默认设置（阅读方式回到纵向；边框等全部回默认）。</summary>
    public RelayCommand ResetSettingsCommand { get; }

    private RgbaColorEditor EditorFor(ColorPart part) => part switch
    {
        ColorPart.Fill => BorderFillColorEditor,
        ColorPart.Outer => BorderOuterColorEditor,
        _ => BorderInnerColorEditor,
    };

    private void SaveBorderColor(ColorPart part)
    {
        var editor = EditorFor(part);
        switch (part)
        {
            case ColorPart.Inner: Cfg.BorderInnerColor = editor.Hex; break;
            case ColorPart.Fill: Cfg.BorderFillColor = editor.Hex; break;
            case ColorPart.Outer: Cfg.BorderOuterColor = editor.Hex; break;
        }
        BorderChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PickBorderColor(ColorPart part, object? parameter)
    {
        if (parameter is string hex) EditorFor(part).Load(hex);
    }

    /// <summary>把所有设置改回默认：配置、颜色编辑器、界面通知一起复位。</summary>
    private void ResetSettings()
    {
        Cfg.ResetToDefaults();
        BorderStyleOverride = null;

        // 编辑器重新加载（会触发 Changed → 写回配置并通知界面，重复一次没关系）
        BorderInnerColorEditor.Load(Cfg.BorderInnerColor);
        BorderFillColorEditor.Load(Cfg.BorderFillColor);
        BorderOuterColorEditor.Load(Cfg.BorderOuterColor);

        OnPropertyChanged(nameof(BorderEnabled));
        OnPropertyChanged(nameof(SingleInstanceEnabled));
        OnPropertyChanged(nameof(BorderInnerSize));
        OnPropertyChanged(nameof(BorderFillSize));
        OnPropertyChanged(nameof(BorderOuterSize));
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(SelectedWheelAction));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(CurrentModeText));
        OnPropertyChanged(nameof(IsPagedMode));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(PageGapPixels));
        OnPropertyChanged(nameof(PageGapText));
        OnPropertyChanged(nameof(SelectedCrossAlignment));
        OnPropertyChanged(nameof(CrossAlignmentHint));
        OnPropertyChanged(nameof(CrossAlignmentOptions));
        OnPropertyChanged(nameof(IsContinuousMode));
        OnPropertyChanged(nameof(LoopNavigation));
        OnPropertyChanged(nameof(LoopHint));

        StatusText = "已恢复默认设置（阅读方式：纵向 上 → 下）";
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        ModeChanged?.Invoke(this, EventArgs.Empty);
        ZoomChanged?.Invoke(this, EventArgs.Empty);
        BorderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>开发 / 截图用：<c>YLT_PICTURE_BORDER=off|demo</c> 临时覆盖边框（demo = 红/黄/蓝的夸张样式）。
    /// 只改显示、**不写配置**，免得截图跑完把用户设置污染成红黄蓝。</summary>
    private void ApplyBorderOverrideFromEnvironment()
    {
        var text = Environment.GetEnvironmentVariable("YLT_PICTURE_BORDER");
        if (string.IsNullOrWhiteSpace(text)) return;

        switch (text.Trim().ToLowerInvariant())
        {
            case "0" or "off" or "false" or "no":
                BorderStyleOverride = PictureBorderStyle.Default with { Enabled = false };
                break;
            case "demo":
                BorderStyleOverride = new PictureBorderStyle(
                    true, 2, 10, 2, "#FFFF4040", "#FFFFD54A", "#FF4A90FF");
                break;
        }
    }

    // ---------------------------------------------------------------- 全屏（沉浸阅读）

    private bool _isFullscreen;
    private bool _controlsVisible = true;

    /// <summary>
    /// 是不是全屏。ViewModel 只记状态，真正的窗口操作由界面（外壳的 <c>IFullscreenHost</c>）做，
    /// 这样自检里没有窗口也能断言状态机（见 <see cref="FullscreenChanged"/>）。
    ///
    /// <para>全屏只是把外壳 / 工具条藏起来、把阅读区铺满屏幕，**当前阅读方式不变**。</para>
    /// </summary>
    public bool IsFullscreen
    {
        get => _isFullscreen;
        private set
        {
            if (!Set(ref _isFullscreen, value)) return;
            ControlsVisible = true;                  // 进 / 出全屏都先把工具条亮出来
            OnPropertyChanged(nameof(FullscreenGlyph));
            OnPropertyChanged(nameof(FullscreenTooltip));
            OnPropertyChanged(nameof(IsToolbarVisible));
            OnPropertyChanged(nameof(ToolbarRowHeight));
            FullscreenChanged?.Invoke(this, value);
        }
    }

    /// <summary>
    /// 全屏时工具条要不要露出来：鼠标一动就露，停 2.5 秒自动缩回去（普通模式永远露着）。
    /// 计时器在界面代码后置里（和播放器同一套手感）。
    /// </summary>
    public bool ControlsVisible
    {
        get => _controlsVisible;
        private set
        {
            if (!Set(ref _controlsVisible, value)) return;
            OnPropertyChanged(nameof(IsToolbarVisible));   // 工具条显隐绑的是 IsToolbarVisible
        }
    }

    /// <summary>鼠标动了 / 刚进全屏 → 把工具条亮出来。</summary>
    public void ShowControls()
    {
        if (!ControlsVisible) ControlsVisible = true;
    }

    /// <summary>鼠标闲置够久 → 把工具条缩回去（普通模式 / 正开着设置面板时不缩）。</summary>
    public void HideControls()
    {
        if (IsFullscreen && !IsSettingsVisible) ControlsVisible = false;
    }

    /// <summary>全屏按钮的图标：Segoe MDL2 的「全屏」E740 / 「退出全屏」E73F。</summary>
    public string FullscreenGlyph => IsFullscreen ? "\uE73F" : "\uE740";

    /// <summary>全屏按钮的悬停提示。</summary>
    public string FullscreenTooltip => IsFullscreen
        ? "退出全屏（F11 / Esc）"
        : "全屏沉浸阅读（F11；鼠标移到顶部调设置）";

    /// <summary>工具条现在可不可见（全屏时跟着鼠标显隐）。</summary>
    public bool IsToolbarVisible => !IsFullscreen || ControlsVisible;

    /// <summary>工具条那一行的高度：全屏时归零，让阅读区铺满（工具条改为浮层，见 View 的 DataTrigger）。</summary>
    public GridLength ToolbarRowHeight => IsFullscreen ? new GridLength(0) : GridLength.Auto;

    /// <summary>全屏状态变了（界面据此去操作真实窗口：藏标题栏 / 侧边栏、铺满屏幕）。参数是目标状态。</summary>
    public event EventHandler<bool>? FullscreenChanged;

    /// <summary>切换全屏（按钮 / F11 / Esc 都走它）。</summary>
    public void ToggleFullscreen() => IsFullscreen = !IsFullscreen;

    /// <summary>强制退出全屏（切走工具、界面卸载时调用，避免留下一个“藏了壳”的窗口）。</summary>
    public void ExitFullscreen()
    {
        if (IsFullscreen) IsFullscreen = false;
    }

    /// <summary>全屏按钮（工具条最右边）。</summary>
    public RelayCommand ToggleFullscreenCommand { get; }

    protected override void OnClosed()
    {
        // 切走工具时一定退出全屏，否则外壳会一直停在被藏起来的状态
        ExitFullscreen();
        IsRecentVisible = false;
    }

    // ---------------------------------------------------------------- 环境变量（开发用）

    /// <summary>开发 / 截图用：<c>YLT_PICTURE_MODE=vertical|ltr|rtl|spread-ltr|spread-rtl|single</c> 直接指定阅读方式。</summary>
    private void ApplyModeOverrideFromEnvironment()
    {
        var text = Environment.GetEnvironmentVariable("YLT_PICTURE_MODE");
        if (string.IsNullOrWhiteSpace(text)) return;

        PictureScrollMode? mode = text.Trim().ToLowerInvariant() switch
        {
            "vertical" or "v" or "上下" or "1" => PictureScrollMode.Vertical,
            "ltr" or "left-to-right" or "lefttoright" or "从左到右" or "2" => PictureScrollMode.HorizontalLeftToRight,
            "rtl" or "right-to-left" or "righttoleft" or "从右到左" or "3" => PictureScrollMode.HorizontalRightToLeft,
            "spread-ltr" or "spreadltr" or "双页左到右" or "4" => PictureScrollMode.SpreadLeftToRight,
            "spread-rtl" or "spreadrtl" or "双页右到左" or "5" => PictureScrollMode.SpreadRightToLeft,
            "single" or "single-page" or "singlepage" or "单页" or "6" => PictureScrollMode.SinglePage,
            _ => null,
        };
        if (mode is null) return;

        Cfg.ScrollMode = mode.Value;
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(CurrentModeText));
        OnPropertyChanged(nameof(IsPagedMode));
    }

    /// <summary>开发 / 截图用：<c>YLT_PICTURE_ZOOM=200</c> 直接指定缩放百分比（截图核对放大后的排版）。</summary>
    private void ApplyZoomOverrideFromEnvironment()
    {
        var text = Environment.GetEnvironmentVariable("YLT_PICTURE_ZOOM");
        if (string.IsNullOrWhiteSpace(text)) return;

        var cleaned = text.Trim().TrimEnd('%', '％').Trim();
        if (!int.TryParse(cleaned, out var percent)) return;

        Cfg.ZoomPercent = PictureScrollMath.EffectiveZoomPercent(percent);
    }

    /// <summary>开发 / 截图用：<c>YLT_PICTURE_FULLSCREEN=1</c> 直接以全屏启动（截图核对沉浸式版式）。</summary>
    private void ApplyFullscreenOverrideFromEnvironment()
    {
        if (IsEnvironmentOn("YLT_PICTURE_FULLSCREEN"))
            _isFullscreen = true;   // 界面 Loaded 时会把它同步给外壳（见 PictureViewerView）
    }

    /// <summary>环境变量开关：不设 / 空 / 0 / false 都算关。</summary>
    internal static bool IsEnvironmentOn(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.Trim().ToLowerInvariant() is not ("0" or "false" or "off" or "no");
    }
}

/// <summary>「最近浏览」面板里的一行：完整路径 + 显示名 + 副标题（路径）。</summary>
public sealed record PictureRecentDisplayItem(string Path, string Name, string Detail);
