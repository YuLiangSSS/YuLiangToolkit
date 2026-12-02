using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.Rendering;
using YuLiangToolkit.App.Themes;
using YuLiangToolkit.App.ViewModels;
using YuLiangToolkit.App.Views;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Input;
using YuLiangToolkit.Core.Notifications;
using YuLiangToolkit.Core.Services;
using YuLiangToolkit.Core.Shell;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Core.Tools;
using YuLiangToolkit.Tools.NotificationLog;
using YuLiangToolkit.Tools.TaskManager;

namespace YuLiangToolkit.App;

public partial class App : Application
{
    /// <summary>单实例协调器（第一个实例开管道服务端；第二实例只负责发消息然后退出）。</summary>
    private static SingleInstance? _singleInstance;

    /// <summary>任务栏右侧的托盘图标（整个进程一个；关窗口时是否「最小化到托盘」以它是否真的在为准）。</summary>
    public static TrayIcon? Tray { get; private set; }

    /// <summary>托盘图标现在是不是真的显示着（没有它就不能把窗口藏起来，否则用户找不回窗口）。</summary>
    public static bool IsTrayVisible => Tray?.IsVisible == true;

    /// <summary>是不是正在真正退出程序。为 true 时「关闭=最小化到托盘」不再拦 Close()。</summary>
    public static bool IsExiting { get; private set; }

    /// <summary>
    /// 主 ViewModel 的进程内引用（启动时存下）。
    /// <para>⚠ 程序退出时**不能**再从 <see cref="Application.MainWindow"/> 取 DataContext：主窗口一关，
    /// WPF 就把 <c>Application.MainWindow</c> 置成 null，<see cref="MainViewModel.ShutdownTools"/> 会被静默跳过，
    /// 工具（播放器）的 <c>OnClosed</c> / 落盘就全丢了 —— 用户报「关掉应用后播放器没记住上次那首 / 进度」
    /// 的根因就是这条（v0.65.1 修）。</para>
    /// </summary>
    private static MainViewModel? _mainViewModel;

    /// <summary>全局快捷键引擎（整个进程一个；退出时释放，注销所有热键并卸下键盘钩子）。</summary>
    private static GlobalShortcutEngine? _shortcutEngine;

    /// <summary>Windows 通知通道（托盘图标是后面才建的，所以这里用「现取」的委托）。</summary>
    private static readonly TrayNotificationSink _trayNotificationSink = new(() => Tray);

    /// <summary>通知历史（所有工具的通知都记一份；由「通知管理」工具展示）。</summary>
    private static NotificationHistory? _notificationHistory;

    /// <summary>历史有变化、等退出时统一写盘。</summary>
    private static bool _notificationHistoryDirty;

    /// <summary>
    /// 退出时把通知历史写盘（只在「记住历史」开着且有变化时写）。
    /// <para>由「通知管理」工具的配置决定记不记；这里读它的配置，避免把「关掉记住」的用户又写一份。</para>
    /// </summary>
    private static void SaveNotificationHistory()
    {
        var history = _notificationHistory;
        if (history is null || !_notificationHistoryDirty) return;

        try
        {
            var config = ToolConfigStore.For(NotificationLogConfig.ToolId, "config.json")
                .Load<NotificationLogConfig>();

            NotificationLogStore.Save(history.Items, config.RememberHistory);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NotificationHistory] 退出时写历史失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 外壳级别的通知偏好（只有「快捷键注册失败」这类没有归属工具的提醒用它）。
    /// <para>各功能自己的通知偏好存在各自配置里（见 <see cref="NotificationSettings"/>），
    /// 这里不集中配置，避免和「每个工具分开设」的设计打架。</para>
    /// </summary>
    private static readonly NotificationSettings DefaultNotificationSettings = new()
    {
        Mode = NotificationMode.InApp,
        Corner = NotificationCorner.BottomRight,
    };

    /// <summary>真正退出程序（托盘「退出」/ 截图模式 / 系统关机）。</summary>
    /// <remarks>
    /// 退出前会先问一遍还活着的工具（<see cref="MainViewModel.ConfirmCloseTools"/>）：
    /// 有未保存的谱面就弹「保存 / 不保存 / 取消」，用户点取消就中止这次退出。
    /// ⚠ 只有**真正退出**走这里；「关闭 = 最小化到托盘」不经过它，所以不会被拦。
    /// </remarks>
    public static void RequestExit()
    {
        if (!ConfirmExitTools()) return;

        IsExiting = true;
        Current?.Shutdown();
    }

    /// <summary>
    /// 退出确认（可能弹窗）。返回 false = 用户取消，别继续退出。
    ///
    /// <para>⚠ 用静态「已确认」标记避免重复弹窗：<see cref="RequestExit"/> 会从好几条路径进来
    /// （托盘 / 任务管理器 / 重启 / 关窗口），一次退出不该弹两次框。</para>
    ///
    /// <para>⚠ <b>截图 / 自动化模式下必须跳过</b>：<c>YLT_SHOT</c> 那条路径会自动
    /// <c>RequestExit()</c>，一旦弹出确认框就没人点，整个自动化会挂在那里等超时。</para>
    /// </summary>
    private static bool ConfirmExitTools()
    {
        if (_exitConfirmed) return true;

        // 截图 / 无头冒烟：没有真人点按钮，直接放行
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("YLT_SHOT")))
        {
            _exitConfirmed = true;
            return true;
        }

        var viewModel = _mainViewModel;
        if (viewModel is null) return true;

        try
        {
            if (!viewModel.ConfirmCloseTools()) return false;
        }
        catch
        {
            // 确认流程本身出错时不要困住用户退出
            return true;
        }

        _exitConfirmed = true;
        return true;
    }

    /// <summary>本次退出已经问过用户了（避免多条退出路径重复弹窗）。</summary>
    private static bool _exitConfirmed;

}
