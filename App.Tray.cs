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

public partial class App
{
    /// <summary>
    /// 建任务栏托盘图标（不引 WinForms，手写 <see cref="TrayIcon"/>）：
    /// 左键 / 双击恢复主窗口；右键菜单 = 显示主窗口 / 主页设置 / 退出。
    ///
    /// <para>托盘建不出来（极端环境）时只写 Debug 输出、**不影响程序启动**；
    /// 此时 <see cref="IsTrayVisible"/> 为 false，「关闭=最小化到托盘」会退化成正常关闭，
    /// 免得窗口藏起来之后用户找不回来。</para>
    /// </summary>
    private static void SetupTrayIcon(MainWindow window, MainViewModel viewModel)
    {
        try
        {
            var tray = new TrayIcon("YuLiang 工具集", () => new[]
            {
                new TrayMenuItem("显示主窗口", window.ShowFromTray, isDefault: true),
                new TrayMenuItem("主页设置…", () =>
                {
                    window.ShowFromTray();
                    viewModel.OpenSettings();
                }),
                TrayMenuItem.Separator,
                new TrayMenuItem("退出 YuLiang 工具集", RequestExit),
            });
            tray.Activated += (_, _) => window.ShowFromTray();
            Tray = tray;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TrayIcon] 创建托盘图标失败：{ex}");
        }
    }
}
