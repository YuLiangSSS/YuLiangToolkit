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
    // ---------- 自定义标题栏窗口控制 ----------

    /// <summary>最大化时按住了标题栏：等鼠标真的拖起来再还原（只点一下不还原，和普通窗口一致）。</summary>
    private bool _titleBarDragPending;

    /// <summary>标题栏按下的位置（窗口内坐标，DIP）—— 还原后光标要抓住的那一点。</summary>
    private Point _titleBarDragStart;

    /// <summary>
    /// 标题栏手动拖拽 + 双击最大化（CaptionHeight=0 时窗口没有原生拖拽区）。
    ///
    /// <para>普通状态直接 <see cref="Window.DragMove"/>；<b>最大化状态先记下按点、抓住鼠标，等鼠标真的拖动起来
    /// 再还原</b>（见 <see cref="OnTitleBarMouseMove"/>）—— 这一点很重要：按下去就还原的话，
    /// 只想点一下标题栏的人会莫名其妙掉出最大化，不是正常窗口的行为。</para>
    /// </summary>
    private void OnTitleBarMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        // 点击窗口按钮时不触发拖拽/双击最大化（事件会冒泡到这里）
        if (e.OriginalSource is DependencyObject source && FindVisualAncestor<Button>(source) is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            CancelTitleBarDrag(sender);
            OnMaximizeClick(sender, e);
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            try { DragMove(); } catch { /* 拖动过程中被中断等情况忽略 */ }
            return;
        }

        if (WindowState == WindowState.Maximized && !_fullscreen)
        {
            _titleBarDragPending = true;
            _titleBarDragStart = e.GetPosition(this);
            if (sender is UIElement element) element.CaptureMouse();
        }
    }

    /// <summary>
    /// 最大化时按住标题栏拖动：超过系统的拖拽判定距离后，把窗口**按最大化前的尺寸还原**，
    /// 并让光标抓住的那一点留在标题栏上原来的位置，再交给 <see cref="Window.DragMove"/> 继续拖。
    /// </summary>
    private void OnTitleBarMouseMove(object sender, MouseEventArgs e)
    {
        if (!_titleBarDragPending) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelTitleBarDrag(sender);
            return;
        }

        // 和窗口管理器一致：移动超过系统拖拽距离（默认 4px 左右）才算“拖”，否则只是一次点击
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _titleBarDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _titleBarDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _titleBarDragPending = false;
        if (sender is UIElement element) element.ReleaseMouseCapture();

        RestoreMaximizedWindowUnderCursor(current);
    }

    private void OnTitleBarMouseLeftUp(object sender, MouseButtonEventArgs e) => CancelTitleBarDrag(sender);

    private void OnTitleBarLostMouseCapture(object sender, MouseEventArgs e) => _titleBarDragPending = false;

    private void CancelTitleBarDrag(object sender)
    {
        _titleBarDragPending = false;
        if (sender is UIElement element) element.ReleaseMouseCapture();
    }

    /// <summary>
    /// 最大化窗口被拖动时的还原：按最大化之前的尺寸摆好，光标抓住的点保持不动（位置计算见
    /// <see cref="WindowDragRestore"/>，纯逻辑有自检），然后接着原生拖动 —— 就是普通窗口拖标题栏的手感。
    /// </summary>
    private void RestoreMaximizedWindowUnderCursor(Point grabInWindow)
    {
        var restore = RestoreBounds;
        var restoreWidth = restore.Width > 0 ? restore.Width : Width;
        var restoreHeight = restore.Height > 0 ? restore.Height : Height;

        var cursor = ToScreenDip(grabInWindow);
        var placement = WindowDragRestore.Compute(
            cursor.X, cursor.Y,
            _titleBarDragStart.X, _titleBarDragStart.Y,
            ActualWidth,
            restoreWidth, restoreHeight,
            SystemParameters.WorkArea,
            MinWidth, MinHeight);

        WindowState = WindowState.Normal;   // 先还原（系统会把窗口放回最大化前的位置 / 大小）
        Width = placement.Width;            // 再按“光标抓点不动”的位置 / 尺寸摆好
        Height = placement.Height;
        Left = placement.Left;
        Top = placement.Top;

        try { DragMove(); } catch { /* 拖动过程中被中断等情况忽略 */ }
    }

    /// <summary>窗口内坐标（DIP）→ 屏幕坐标（DIP）。<see cref="Visual.PointToScreen"/> 给的是物理像素。</summary>
    private Point ToScreenDip(Point pointInWindow)
    {
        var device = PointToScreen(pointInWindow);
        var (scaleX, scaleY) = GetScale();
        return new Point(device.X / scaleX, device.Y / scaleY);
    }

    private static T? FindVisualAncestor<T>(DependencyObject? obj) where T : DependencyObject
    {
        while (obj is not null)
        {
            if (obj is T match) return match;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return null;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
        => Close();

    // ---------- 标题栏「日期时间」→ 弹出小日历（v1.46.0） ----------

    /// <summary>小日历浮窗（复用同一个实例，关闭后只隐藏）。</summary>
    private Window? _miniCalendarWindow;

    /// <summary>截图 / 调试：<c>YLT_MINICAL=1</c> 启动后自动把标题栏小日历弹出来。</summary>
    private static bool IsMiniCalendarDebugRequested()
        => Environment.GetEnvironmentVariable("YLT_MINICAL") is "1" or "on" or "true";

    /// <summary>
    /// 点标题栏右上角的日期 → 在它正下方弹出小日历。
    /// <para>浮窗不抢焦点、不进任务栏；点窗口外 / 按 Esc 就关。
    /// 已经在显示时再点一次 = 收起（和 Windows 那个行为一致）。</para>
    /// </summary>
    private void OnTitleBarDateClick(object sender, RoutedEventArgs e)
    {
        if (_miniCalendarWindow is { IsVisible: true })
        {
            _miniCalendarWindow.Hide();
            return;
        }

        _miniCalendarWindow ??= CreateMiniCalendarWindow();
        PositionMiniCalendar();

        _miniCalendarWindow.Show();
        _miniCalendarWindow.Activate();
    }

    /// <summary>创建（或复用）小日历浮窗。</summary>
    private Window CreateMiniCalendarWindow()
    {
        var window = new Window
        {
            Owner = this,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Topmost = true,
            Content = new MiniCalendarPanel(),
        };

        // 失去焦点就收起（点别处 = 关掉），但不影响「再点一次收起」
        window.Deactivated += (_, _) => window.Hide();

        // 布局完成后把位置算准（SizeToContent 在 Show 之前 ActualWidth 还是 0）
        window.Loaded += OnMiniCalendarLoaded;

        // Esc 关闭
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            window.Hide();
            args.Handled = true;
        };

        return window;
    }

    /// <summary>把浮窗贴到标题栏按钮的正下方（右侧对齐，别超出屏幕）。</summary>
    private void PositionMiniCalendar()
    {
        if (_miniCalendarWindow is not { } window) return;

        var anchor = TitleBarDateButton;
        if (!anchor.IsVisible) return;

        window.UpdateLayout();

        var origin = anchor.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(this);

        // 右对齐：浮窗右边缘 = 按钮右边缘
        var anchorWidth = anchor.ActualWidth * dpi.DpiScaleX;
        var width = window.ActualWidth > 0 ? window.ActualWidth * dpi.DpiScaleX : 272 * dpi.DpiScaleX;

        var left = origin.X + anchorWidth - width;
        var top = origin.Y + anchor.ActualHeight * dpi.DpiScaleY + 6 * dpi.DpiScaleY;

        // 别超出屏幕
        var workArea = SystemParameters.WorkArea;
        var maxLeft = workArea.Right - width - 8;
        var minLeft = workArea.Left + 8;
        left = Math.Clamp(left, minLeft, Math.Max(minLeft, maxLeft));

        window.Left = left / dpi.DpiScaleX;
        window.Top = top / dpi.DpiScaleY;
    }

    /// <summary>程序退出前把浮窗关掉（否则「关闭=最小化到托盘」时会留一个孤儿窗口）。</summary>
    private void CloseMiniCalendar()
    {
        if (_miniCalendarWindow is null) return;

        try
        {
            _miniCalendarWindow.Close();
        }
        catch
        {
            // 退出流程忽略
        }

        _miniCalendarWindow = null;
    }

    /// <summary>浮窗显示出来之后把位置算准（SizeToContent 要等布局完成才知道实际尺寸）。</summary>
    private void OnMiniCalendarLoaded(object sender, RoutedEventArgs e)
    {
        if (_miniCalendarWindow is not { IsLoaded: true } window) return;
        PositionMiniCalendar();
    }
}
