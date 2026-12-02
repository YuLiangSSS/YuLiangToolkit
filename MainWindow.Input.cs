using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.ViewModels;
using YuLiangToolkit.App.Views;
using YuLiangToolkit.Core.Services;
using YuLiangToolkit.Core.Tools;

namespace YuLiangToolkit.App;

public partial class MainWindow
{
    // ---------- 标签页：Ctrl+单击 / 右键「在新标签页打开」 / 历史菜单 ----------

    /// <summary>
    /// 浏览器式标签快捷键：Ctrl+T 新建、Ctrl+W 关闭当前、Ctrl+Tab / Ctrl+Shift+Tab 切换。
    /// 只有标签页功能开着时才接管；没开时完全不拦键盘。
    /// </summary>
    private void OnShellPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_shellVm is not { ToolTabsEnabled: true }) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;

        switch (e.Key)
        {
            case Key.T when (Keyboard.Modifiers & ModifierKeys.Shift) == 0:
                _shellVm.NewTab();
                e.Handled = true;
                break;

            case Key.W when (Keyboard.Modifiers & ModifierKeys.Shift) == 0:
                _shellVm.CloseActiveTab();
                e.Handled = true;
                break;

            case Key.Tab:
                _shellVm.SwitchTab((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Ctrl+左键：在标签页功能开启时，把鼠标下的导航项放到新标签页打开（不改变当前页）。</summary>
    private void OnShellPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (_shellVm is not { ToolTabsEnabled: true }) return;

        var target = ResolveNavigationTarget(e.OriginalSource as DependencyObject);
        if (target is null) return;

        _shellVm.OpenLocationInNewTab(target);
        e.Handled = true;
    }

    /// <summary>右键任意可导航的卡片 / 侧栏项 / 面包屑：弹出「在新标签页打开」。</summary>
    private void OnShellPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_shellVm is not { ToolTabsEnabled: true }) return;

        var target = ResolveNavigationTarget(e.OriginalSource as DependencyObject);
        if (target is null) return;

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("DarkContextMenuStyle"),
            Placement = PlacementMode.MousePoint,
            PlacementTarget = e.OriginalSource as UIElement,
        };
        menu.Resources[typeof(MenuItem)] = (Style)FindResource("DarkMenuLeafItemStyle");
        menu.Resources[typeof(Separator)] = (Style)FindResource("DarkMenuSeparatorStyle");

        var openInNewTab = new MenuItem
        {
            Header = "在新标签页打开",
            InputGestureText = "Ctrl+单击",
        };
        openInNewTab.Click += (_, _) => _shellVm?.OpenLocationInNewTab(target);
        menu.Items.Add(openInNewTab);

        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>← / → 右键：列出当前标签页里能后退 / 前进的页面，点一条直接跳过去（Chrome 行为）。</summary>
    private void OnHistoryButtonContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button || _shellVm is null)
        {
            e.Handled = true;
            return;
        }

        var forward = string.Equals(button.Tag as string, "forward", StringComparison.OrdinalIgnoreCase);
        var entries = _shellVm.GetHistoryMenuEntries(forward);
        if (entries.Count == 0)
        {
            e.Handled = true;   // 没有历史就不弹空菜单
            return;
        }

        menu.Items.Clear();
        foreach (var entry in entries)
        {
            var item = new MenuItem
            {
                Header = $"{entry.Location.Emoji} {entry.Location.Title}",
                Style = (Style)FindResource("DarkMenuLeafItemStyle"),
            };
            item.Click += (_, _) => _shellVm.GoToHistoryIndex(entry.Index);
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// 从鼠标下的元素往上找「可导航目标」：主页卡片 / 类别卡片 / 侧栏项 / 面包屑，
    /// 以及少数命令按钮（主页、主页设置）。找不到就返回 null，不影响工具页自己的右键菜单。
    /// </summary>
    private ShellLocation? ResolveNavigationTarget(DependencyObject? source)
    {
        if (_shellVm is null) return null;

        for (var node = source; node is not null; node = ParentOf(node))
        {
            if (node is FrameworkElement { DataContext: { } data })
            {
                switch (data)
                {
                    case ToolCard card:
                        return ShellLocation.ForTool(card.Tool);

                    case CategoryCard card:
                        return ShellLocation.ForCategory(card.Node);

                    case NavItem nav:
                        return nav.Tool is { } navTool
                            ? ShellLocation.ForTool(navTool)
                            : nav.Node is { } navNode
                                ? ShellLocation.ForCategory(navNode)
                                : ShellLocation.Home;

                    case BreadcrumbItem crumb:
                        if (crumb.IsSettings) return ShellLocation.Settings;
                        if (crumb.Tool is { } crumbTool) return ShellLocation.ForTool(crumbTool);
                        if (crumb.Node is { } crumbNode)
                            return crumbNode.IsRoot ? ShellLocation.Home : ShellLocation.ForCategory(crumbNode);
                        break;

                    case ShellLocation location:
                        return location;
                }
            }

            // 部分按钮的 DataContext 是 MainViewModel（例如主页设置 / 主页按钮），按命令反查目标。
            if (node is Button button)
            {
                if (ReferenceEquals(button.Command, _shellVm.OpenSettingsCommand)) return ShellLocation.Settings;
                if (ReferenceEquals(button.Command, _shellVm.GoHomeCommand)) return ShellLocation.Home;
                if (ReferenceEquals(button.Command, _shellVm.NavigateParentCommand)) return _shellVm.CurrentParentLocation;
                if (ReferenceEquals(button.Command, _shellVm.OpenToolCommand))
                {
                    return button.CommandParameter switch
                    {
                        ToolCard card => ShellLocation.ForTool(card.Tool),
                        ITool tool => ShellLocation.ForTool(tool),
                        _ => null,
                    };
                }
            }
        }

        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject? node)
    {
        if (node is null) return null;
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent is not null) return visualParent;
        }
        return LogicalTreeHelper.GetParent(node);
    }
}
