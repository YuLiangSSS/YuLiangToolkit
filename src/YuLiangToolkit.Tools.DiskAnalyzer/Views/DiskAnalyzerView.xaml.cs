using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YuLiangToolkit.Tools.AppDataCleaner.Views;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;
using YuLiangToolkit.Tools.DiskAnalyzer.ViewModels;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Views;

/// <summary>
/// 「磁盘分析器」页面代码后置：只做三件必须碰控件的事——
/// ① 树节点的选中 / 展开同步给 ViewModel；② 双击子项下钻；③ 饼图 / 树图的数据灌进自绘控件。
/// 其余逻辑全在 <see cref="DiskAnalyzerViewModel"/> 里。
/// </summary>
public partial class DiskAnalyzerView : UserControl
{
    private DiskAnalyzerViewModel? _viewModel;
    private AppDataCleanerView? _appDataView;

    public DiskAnalyzerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Treemap.TileClicked += OnTreemapTileClicked;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.AppDataViewModelChanged -= OnAppDataViewModelChanged;
        }

        _viewModel = e.NewValue as DiskAnalyzerViewModel;

        if (_viewModel is null) return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.AppDataViewModelChanged += OnAppDataViewModelChanged;

        // ViewModel 可能在建视图之前就已经切到了 AppData 页签（构造里读配置 / 调试环境变量），
        // 那时事件还没有订阅者，这里补一次同步，否则页签是空的
        OnAppDataViewModelChanged(this, EventArgs.Empty);
        RefreshVisuals();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DiskAnalyzerViewModel.CurrentSeries):
            case nameof(DiskAnalyzerViewModel.SelectedTitle):
            case nameof(DiskAnalyzerViewModel.IsPieMode):
            case nameof(DiskAnalyzerViewModel.IsTreemapMode):
                RefreshVisuals();
                break;
            case nameof(DiskAnalyzerViewModel.SelectedNode):
                SyncTreeSelection();
                break;
        }
    }

    /// <summary>把当前节点的子项灌进饼图 / 矩形树图。</summary>
    private void RefreshVisuals()
    {
        if (_viewModel is null) return;

        var series = _viewModel.CurrentSeries;
        var title = _viewModel.SelectedNode?.Name ?? "";
        var subtitle = _viewModel.SelectedNode?.SizeText ?? "";

        // 还没扫描时外层已经有一句提示，画布上别再叠一层；
        // 已经扫描、但当前节点没有子项（比如点到文件）时，画布自己说明一句。
        var emptyText = _viewModel.SelectedNode is null ? "" : "这个节点下没有可统计的子项";
        PieChart.EmptyText = emptyText;
        Treemap.EmptyText = emptyText;

        PieChart.SetItems(series, title, subtitle);
        Treemap.SetItems(series);
    }

    /// <summary>ViewModel 移动了当前位置（↑ / ⌂ / 下钻）后，让树跟着选中并展开。</summary>
    private void SyncTreeSelection()
    {
        var node = _viewModel?.SelectedNode;
        if (node is null) return;

        // 树是按需展开的：先把从根到目标的每一层都展开，否则容器还没生成、选不中
        var chain = new List<DiskNode>();
        var cursor = node;
        while (cursor is not null)
        {
            chain.Add(cursor);
            cursor = cursor.Parent;
        }
        chain.Reverse();

        ItemsControl parent = DiskTree;
        TreeViewItem? container = null;
        foreach (var item in chain)
        {
            container = FindContainer(parent, item);
            if (container is null) break;
            container.IsExpanded = true;
            container.UpdateLayout();
            parent = container;
        }

        if (container is not null) container.IsSelected = true;
    }

    private static TreeViewItem? FindContainer(ItemsControl parent, object item)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem direct) return direct;

        // 容器还没生成（虚拟化）：退一步按 DataContext 找
        for (var i = 0; i < parent.Items.Count; i++)
        {
            if (parent.ItemContainerGenerator.ContainerFromIndex(i) is not TreeViewItem child) continue;
            if (ReferenceEquals(child.DataContext, item)) return child;
        }
        return null;
    }

    private void OnTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is DiskNode node) _viewModel?.SelectNodeFromTree(node);
    }

    /// <summary>展开某个节点时，如果它下面还有很多层没展开，先只展开这一层（其余按需）。</summary>
    private void OnTreeItemExpanded(object sender, RoutedEventArgs e)
    {
        // 纯界面行为，暂不需要额外处理；保留事件挂点方便以后加「展开时统计」之类
        e.Handled = false;
    }

    private void OnSubItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: DiskEntry entry }) return;
        if (!entry.IsDirectory) return;

        // 双击文件夹 = 下钻到它
        _viewModel?.SelectNodeFromTree(entry.Node);
        e.Handled = true;
    }

    private void OnTreemapTileClicked(object? sender, string name)
    {
        var node = _viewModel?.SelectedNode;
        var target = node?.Children?.FirstOrDefault(child =>
            string.Equals(child.Name, name, StringComparison.Ordinal));
        if (target is not null) _viewModel?.SelectNodeFromTree(target);
    }

    private void OnAppDataViewModelChanged(object? sender, EventArgs e)
    {
        if (_viewModel?.AppDataViewModel is null)
        {
            AppDataHost.Content = null;
            return;
        }

        _appDataView ??= new AppDataCleanerView { DataContext = _viewModel.AppDataViewModel };
        AppDataHost.Content = _appDataView;
    }
}
