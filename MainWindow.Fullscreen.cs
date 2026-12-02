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
    // ---------- 全屏（IFullscreenHost） ----------

    /// <summary>当前是不是全屏状态。</summary>
    public bool IsFullscreen => _fullscreen;

    /// <summary>
    /// 进入 / 退出全屏。返回操作之后的状态。
    ///
    /// <para>做法（两步都要）：</para>
    /// <list type="number">
    ///   <item>把标题栏 / 工具条 / 状态栏的行高改成 0、侧边栏列宽改成 0，并把窗口最大化到**整块显示器**；</item>
    ///   <item><b>把 Windows 任务栏真的藏起来</b>（<see cref="TaskbarHider"/>）。
    ///   光靠“铺满 + 置顶”盖不住它 —— 任务栏自己也是置顶窗口，z 序不一定听我们的（v0.9.2 翻车点）。</item>
    /// </list>
    /// <para>退出时全部还原；失活 / 最小化时也会把任务栏还回去（见 <see cref="SyncTaskbar"/>）。</para>
    /// </summary>
    public bool SetFullscreen(bool on)
    {
        if (on == _fullscreen) return _fullscreen;
        if (on) EnterFullscreen();
        else ExitFullscreen();
        return _fullscreen;
    }

    private void EnterFullscreen()
    {
        _restoreState = WindowState;
        _restoreBounds = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        _restoreTopmost = Topmost;

        // 藏掉外壳（行高 / 列宽归零，边框跟着一起消失）
        TitleRow.Height = new GridLength(0);
        ToolbarRow.Height = new GridLength(0);
        StatusRow.Height = new GridLength(0);
        CaptureSidebarWidth();     // 先记住用户拖过的宽度，退出全屏时还原（隐藏着就保持隐藏）
        CaptureTabSidebarWidth();
        HideAllLeftChrome();

        _fullscreen = true;                 // 先置位：下面最大化时 WndProc 才会按整块显示器算
        WindowState = WindowState.Normal;   // 先还原，避免“Normal → Maximized”被当成同尺寸而忽略
        WindowState = WindowState.Maximized;
        Topmost = true;                     // 置顶：盖住其它普通窗口；任务栏另外用 Hide 藏掉

        // 直接藏任务栏：此刻 IsActive 可能还没变成 true，所以不能走 SyncTaskbar 的判断。
        // 之后由看门狗每 400ms 补一次（explorer 会把任务栏自己显示回来，见 OnTaskbarWatchTick）。
        TaskbarHider.Hide();
        _taskbarWatch.Start();

        // 窗口最大化后系统会套一个“工作区大小”的 Region（正好把任务栏那 48px 裁掉）→ 底部黑条 / 控制条被裁。
        // 先清一次，再排一次（最大化 / 激活之后系统可能又套上；看门狗每 400ms 还会兜底）。
        ClearFullscreenRegion();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ClearFullscreenRegion));
    }

    private void ExitFullscreen()
    {
        _taskbarWatch.Stop();
        TaskbarHider.Restore();             // 第一件事就把任务栏还回去
        Topmost = _restoreTopmost;

        TitleRow.Height = new GridLength(40);
        ToolbarRow.Height = GridLength.Auto;
        StatusRow.Height = GridLength.Auto;

        _fullscreen = false;                // 再清：还原窗口时又按工作区算
        ApplyLeftDockLayout();              // 按主页设置恢复左侧栏（隐藏着就保持收起的宽度 / 分隔条）
        var restoreState = _restoreState;
        if (restoreState == WindowState.Maximized)
        {
            // ⚠ 不能直接 WindowState = Maximized：进入全屏时窗口本来就是 Maximized，
            // 直接赋同一个值 WPF 不会重新发 WM_GETMINMAXINFO，窗口会保留“整块显示器”的尺寸
            // （任务栏虽然还回来了，但被窗口盖住，看起来像全屏没退干净）。
            // 先回 Normal 再 Maximized，让 WndProc 按工作区重新算一次最大化矩形。
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = restoreState;
            if (restoreState == WindowState.Normal && _restoreBounds.Width > 0 && _restoreBounds.Height > 0)
            {
                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
            }
        }

        // 退出后再兜一次：正常最大化是有任务栏的普通最大化（不是全屏）
        TaskbarHider.Restore();
    }
}
