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
    /// <summary>开发调试用：将当前界面渲染为 PNG 并退出（由 App 的 YLT_SHOT 环境变量触发）。</summary>
    public void CaptureTo(string path)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            // 调试：YLT_SHOT_DELAY_MS=2000 让截图前多等一会儿（验证全屏工具条 1 秒自动收起等时序用）
            var captureDelay = 1200;
            if (int.TryParse(Environment.GetEnvironmentVariable("YLT_SHOT_DELAY_MS"), out var customDelay)
                && customDelay >= 0)
            {
                captureDelay = Math.Min(customDelay, 30_000);
            }
            await Task.Delay(captureDelay);
            try
            {
                var w = (int)Math.Max(1, ActualWidth);
                var h = (int)Math.Max(1, ActualHeight);
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);

                // 先铺一层窗口底色：RenderTargetBitmap 只渲染传入的视觉树、**不含 Window.Background**，
                // 不铺的话默认主题（内容区透明）在 PNG 里就是透明像素 → 看图软件垫白底，截图看着发白。
                // 这层只影响调试截图，不影响界面本身。
                var background = new DrawingVisual();
                using (var drawing = background.RenderOpen())
                {
                    drawing.DrawRectangle(Background ?? Brushes.Black, null, new Rect(0, 0, w, h));
                }
                rtb.Render(background);

                if (Content is Visual visual) rtb.Render(visual);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(path))
                {
                    encoder.Save(fs);
                }
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(path + ".err.txt", ex.ToString()); } catch { /* 忽略 */ }
            }
            App.RequestExit();   // 截图模式强制退出（不受「关闭=最小化到托盘」影响）
        });
    }
}
