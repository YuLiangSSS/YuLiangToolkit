using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.Rendering;
using YuLiangToolkit.App.Themes;
using YuLiangToolkit.App.Views;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Effects;
using YuLiangToolkit.Core.Input;
using YuLiangToolkit.Core.Maintenance;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Services;
using YuLiangToolkit.Core.Shell;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Core.Tools;

// 避开 System.Windows.ThemeMode（WPF 自带的同名枚举）：本文件的 ThemeMode 一律指外壳的深浅模式
using ThemeMode = YuLiangToolkit.App.Themes.ThemeMode;

namespace YuLiangToolkit.App.ViewModels;

public partial class MainViewModel
{
    // ---------- 背景图（v0.43.0，「主页设置 → 界面风格 → 背景图」） ----------
    //
    // 图片本体复制进 Data\shell\background\（文件操作见 ShellBackgroundImage），配置里只存文件名。
    // 这里只负责：读配置 → 解码成 ImageSource → 给主窗口背景层绑定；
    // 背景图只在半透明风格（液态玻璃 / 毛玻璃 / 亚克力）下显示，默认深色风格不显示。

    /// <summary>解码时最大保留宽度（超大壁纸按这个宽度解码，省内存；之后换图 / 清掉都会重新加载）。</summary>
    private const int MaxBackgroundDecodeWidth = 2560;

    private ImageSource? _backgroundImageSource;

    /// <summary>当前背景图（已解码并冻结；<c>null</c> = 没设置 / 文件不见了）。只读绑定。</summary>
    public ImageSource? BackgroundImageSource => _backgroundImageSource;

    /// <summary>有没有可用的背景图（设置页缩略图 / 主窗口背景层都用它控制显隐）。</summary>
    public bool HasBackgroundImage => _backgroundImageSource is not null;

    /// <summary>
    /// 配置里是不是记着一份背景图（**文件丢了也算 true**）：让「清除背景图」在文件丢失时仍然可点，
    /// 不然用户只能重新选一张才能消掉那段失效配置。
    /// </summary>
    public bool HasBackgroundImageSetting => !string.IsNullOrWhiteSpace(_shell.BackgroundImage);

    /// <summary>
    /// 背景图铺法：<c>false</c>（默认）= 铺满窗口、保持比例、多余部分裁掉；
    /// <c>true</c> = 完整显示整张图（可能留边）。两种都不拉伸变形。读写 <see cref="ShellConfig.BackgroundImageFitWhole"/>。
    /// </summary>
    public bool BackgroundImageFitWhole
    {
        get => _shell.BackgroundImageFitWhole;
        set
        {
            if (_shell.BackgroundImageFitWhole == value) return;
            _shell.BackgroundImageFitWhole = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BackgroundImageStretch));
        }
    }

    /// <summary>WPF 的 <see cref="System.Windows.Media.Stretch"/>（铺满 = UniformToFill / 完整 = Uniform）。</summary>
    public Stretch BackgroundImageStretch => _shell.BackgroundImageFitWhole ? Stretch.Uniform : Stretch.UniformToFill;

    /// <summary>
    /// 背景图模糊半径（**按当前风格读配置**，每套半透明风格各自记住一个值，v0.43.1）：
    /// 液态玻璃默认 0（清晰）、毛玻璃默认 28、亚克力默认 20。
    /// 模糊只作用在背景图上（静态一层，不跑动画），面板 / 文字永远清晰。
    /// </summary>
    public double BackgroundImageBlurRadius => UiTheme switch
    {
        UiTheme.FrostedGlass => ShellBackdropSettings.ClampBlurRadius(_shell.FrostedGlassBlurRadius),
        UiTheme.Acrylic => ShellBackdropSettings.ClampBlurRadius(_shell.AcrylicBlurRadius),
        UiTheme.LiquidGlass => ShellBackdropSettings.ClampBlurRadius(_shell.LiquidGlassBlurRadius),
        _ => 0,
    };

    // ---------- 背景图模糊度滑块（v0.43.1；选中哪个半透明风格，就在它下面出现一条） ----------
    //
    // 三条滑块共用设置页的 EffectSliderTemplate（和点击效果的参数滑块长得一样），
    // 只有对应风格被选中时才由 XAML 显示（Visibility 绑 <风格>ThemeSelected）。
    // 值分别存 ShellConfig 的三个字段，拖动立即生效并自动落盘。

    /// <summary>液态玻璃风格下「背景图模糊度」滑块（选中液态玻璃时才显示）。</summary>
    public ShellSliderOption LiquidGlassBlurOption { get; private set; } = null!;

    /// <summary>毛玻璃风格下「背景图模糊度」滑块（选中毛玻璃时才显示）。</summary>
    public ShellSliderOption FrostedGlassBlurOption { get; private set; } = null!;

    /// <summary>亚克力风格下「背景图模糊度」滑块（选中亚克力时才显示）。</summary>
    public ShellSliderOption AcrylicBlurOption { get; private set; } = null!;

    /// <summary>按当前配置建三条模糊度滑块（构造时调用一次；重建配置后用 <see cref="SyncThemeBlurOptions"/> 同步）。</summary>
    private void InitializeThemeBlurOptions()
    {
        LiquidGlassBlurOption = CreateThemeBlurOption(
            "theme-blur-liquid", UiTheme.LiquidGlass, _shell.LiquidGlassBlurRadius,
            value => _shell.LiquidGlassBlurRadius = value);
        FrostedGlassBlurOption = CreateThemeBlurOption(
            "theme-blur-frosted", UiTheme.FrostedGlass, _shell.FrostedGlassBlurRadius,
            value => _shell.FrostedGlassBlurRadius = value);
        AcrylicBlurOption = CreateThemeBlurOption(
            "theme-blur-acrylic", UiTheme.Acrylic, _shell.AcrylicBlurRadius,
            value => _shell.AcrylicBlurRadius = value);
    }

    private ShellSliderOption CreateThemeBlurOption(
        string id, UiTheme theme, double value, Action<double> write)
        => new(id, "theme", "背景图模糊度", ShellBackdropSettings.DescribeBlur(theme),
            ShellBackdropSettings.BlurRadiusRange, value, ShellBackdropSettings.BlurUnit,
            changed =>
            {
                write(changed);
                // 主窗口的 GlassBackdrop 绑定的是 BackgroundImageBlurRadius，通知它重新套 BlurEffect
                OnPropertyChanged(nameof(BackgroundImageBlurRadius));
            });

    /// <summary>「重建配置」把外壳配置改回默认后，把三条滑块的值同步回配置里的新值。</summary>
    private void SyncThemeBlurOptions()
    {
        LiquidGlassBlurOption.Value = _shell.LiquidGlassBlurRadius;
        FrostedGlassBlurOption.Value = _shell.FrostedGlassBlurRadius;
        AcrylicBlurOption.Value = _shell.AcrylicBlurRadius;
    }

    // ---------- 右键菜单外观（v1.50.x：模糊 + 滑出） ----------
    //
    // 这里只做「配置 → 设置页选项 / 全局渲染器」的桥：
    // 模糊材质只有半透明主题才真正生效（ResolveBlurStyle 统一判定），纯色 / 道系 / 云间天上自动关闭；
    // 出现效果与主题无关，默认也不碰原生弹出。

    /// <summary>「右键菜单模糊」下拉框的选项（自动 / 关闭 / 液态玻璃 / 毛玻璃 / 亚克力）。</summary>
    public IReadOnlyList<ContextMenuBlurOption> ContextMenuBlurOptions => ContextMenuAppearanceSettings.BlurOptions;

    /// <summary>当前选择的右键菜单模糊 Id（存 ShellConfig.ContextMenuBlur）。</summary>
    public string SelectedContextMenuBlurId
    {
        get => ContextMenuAppearanceSettings.IdOf(_shell.ContextMenuBlur);
        set
        {
            if (!ContextMenuAppearanceSettings.TryParseBlurId(value, out var style)) return;
            if (_shell.ContextMenuBlur == style) return;
            _shell.ContextMenuBlur = style;
            NotifyContextMenuChanged();
            SyncContextMenuEffects();
        }
    }

    /// <summary>当前界面主题有没有半透明面板：没有的话右键菜单模糊自动不生效，下拉框也置灰。</summary>
    public bool ContextMenuBlurAvailable => ThemeManager.HasTranslucentSurface(UiTheme);

    /// <summary>模糊度滑块是否显示（不透明主题 / 手动关闭时不显示，省得用户白调）。</summary>
    public bool ContextMenuBlurSliderVisible
        => ContextMenuBlurAvailable && _shell.ContextMenuBlur != ContextMenuBlurStyle.None;

    /// <summary>模糊选择下方的说明（会随主题 / 选择变化）。</summary>
    public string ContextMenuBlurDescription => ContextMenuAppearanceSettings.DescribeBlur(_shell.ContextMenuBlur, UiTheme);

    /// <summary>右键菜单模糊度滑块（复用「特效参数」模板）。</summary>
    public ShellSliderOption ContextMenuBlurOption { get; private set; } = null!;

    /// <summary>「右键菜单出现效果」下拉框的选项（默认 / 滑出）。</summary>
    public IReadOnlyList<ContextMenuAnimationOption> ContextMenuAnimationOptions
        => ContextMenuAppearanceSettings.AnimationOptions;

    /// <summary>当前选择的右键菜单出现效果 Id（存 ShellConfig.ContextMenuAnimation）。</summary>
    public string SelectedContextMenuAnimationId
    {
        get => ContextMenuAppearanceSettings.IdOf(_shell.ContextMenuAnimation);
        set
        {
            var style = ContextMenuAppearanceSettings.ParseAnimationId(value);
            if (_shell.ContextMenuAnimation == style) return;
            _shell.ContextMenuAnimation = style;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ContextMenuAnimationDescription));
            SyncContextMenuEffects();
        }
    }

    /// <summary>出现效果下方的一句说明。</summary>
    public string ContextMenuAnimationDescription
        => ContextMenuAppearanceSettings.DescribeAnimation(_shell.ContextMenuAnimation);

    private void InitializeContextMenuOptions()
    {
        ContextMenuBlurOption = new ShellSliderOption(
            "context-menu-blur", "context-menu", "右键菜单模糊度",
            ContextMenuAppearanceSettings.DescribeBlurRadius(),
            ContextMenuAppearanceSettings.BlurRadiusRange,
            _shell.ContextMenuBlurRadius, " px",
            value =>
            {
                _shell.ContextMenuBlurRadius = value;
                SyncContextMenuEffects();
            });
    }

    /// <summary>把配置里的右键菜单设置同步到滑块 / 说明，并更新全局渲染器。</summary>
    private void SyncContextMenuOptions()
    {
        ContextMenuBlurOption.Value = _shell.ContextMenuBlurRadius;
        NotifyContextMenuChanged();
        SyncContextMenuEffects();
    }

    private void NotifyContextMenuChanged()
    {
        OnPropertyChanged(nameof(SelectedContextMenuBlurId));
        OnPropertyChanged(nameof(ContextMenuBlurAvailable));
        OnPropertyChanged(nameof(ContextMenuBlurSliderVisible));
        OnPropertyChanged(nameof(ContextMenuBlurDescription));
        OnPropertyChanged(nameof(SelectedContextMenuAnimationId));
        OnPropertyChanged(nameof(ContextMenuAnimationDescription));
    }

    /// <summary>把当前有效材质 / 模糊度 / 动画交给全局 ContextMenu 类处理器。</summary>
    private void SyncContextMenuEffects()
        => ContextMenuEffects.Configure(
            ContextMenuAppearanceSettings.ResolveBlurStyle(_shell.ContextMenuBlur, UiTheme),
            ContextMenuAppearanceSettings.ClampBlurRadius(_shell.ContextMenuBlurRadius),
            _shell.ContextMenuAnimation);

    // ---------- 云间天上：云朵速度 / 密度（v0.91.0，只在选中云间天上时显示） ----------

    /// <summary>云朵速度（倍率，绑给 <c>GlassBackdrop.CloudSpeed</c>）。</summary>
    public double CloudSpeed => _shell.CloudSpeed;

    /// <summary>云朵密度（白天 / 夜晚每层显示几朵，绑给 <c>GlassBackdrop.CloudDensity</c>）。</summary>
    public int CloudDensity => _shell.CloudDensity;

    /// <summary>云间天上的两条设置滑块（设置页用和特效参数同一个模板）。</summary>
    public IReadOnlyList<ShellSliderOption> CloudSliders { get; private set; } = Array.Empty<ShellSliderOption>();

    private void InitializeCloudOptions()
    {
        CloudSliders = new[]
        {
            new ShellSliderOption(
                "cloud-speed", "cloud", "云朵速度", "云从右往左飘的横向速度；1.0 × = 原来的基准速度，最高 150 ×。",
                new CursorEffectRange(0.0, 150.0, 0.5), _shell.CloudSpeed, " ×",
                value =>
                {
                    _shell.CloudSpeed = value;
                    OnPropertyChanged(nameof(CloudSpeed));
                }),
            new ShellSliderOption(
                "cloud-density", "cloud", "云朵密度", "白天 / 夜晚每层显示几朵云；按窗口高度上下均匀分布。",
                new CursorEffectRange(1.0, 100.0, 1.0), _shell.CloudDensity, " 个",
                value =>
                {
                    _shell.CloudDensity = (int)Math.Round(value);
                    OnPropertyChanged(nameof(CloudDensity));
                }),
        };
    }

    private void SyncCloudOptions()
    {
        if (CloudSliders.Count < 2) return;
        CloudSliders[0].Value = _shell.CloudSpeed;
        CloudSliders[1].Value = _shell.CloudDensity;
    }

    // ---------- 渲染 GPU（v0.96.0，「主页设置 → 渲染与性能」） ----------
    //
    // 云间天上的云朵 / 液态玻璃的光晕都由 WPF 画：Windows 把本程序分到核显、或者 WPF 退回软件渲染时
    // 就会卡。这里让用户选择「自动 / 高性能 / 节能 / 软件渲染」，选完写进 Windows 图形首选项
    // （和系统设置里的同名选项是同一份注册表数据），重启本程序后生效。
    // 纯逻辑在 Models/ShellRenderGpu.cs，注册表 / WPF 渲染模式在 Views/Rendering/GpuRenderPreference.cs。

    /// <summary>「渲染显卡」下拉框的四个选项（和自检共用同一份清单）。</summary>
    public IReadOnlyList<ShellRenderGpuOption> RenderGpuOptions => ShellRenderGpuSettings.Options;

    /// <summary>当前选择的渲染 GPU 模式（存 <c>Config\shell\config.json</c> 的 <c>renderGpu</c>）。</summary>
    public ShellRenderGpu RenderGpuMode => _shell.RenderGpu ?? ShellRenderGpu.Auto;

    /// <summary>
    /// 绑定下拉框的 Id（和「光标样式」同一套 SelectedValuePath 写法）。
    /// 改一下就写 Windows 图形首选项（软件渲染不写），并立刻把「需要重启」状态通知到界面。
    /// </summary>
    public string SelectedRenderGpuId
    {
        get => ShellRenderGpuSettings.IdOf(RenderGpuMode);
        set
        {
            if (!ShellRenderGpuSettings.TryParseId(value, out var mode)) return;
            if (mode == RenderGpuMode && _renderGpuWriteError is null) return;

            _shell.RenderGpu = mode;

            // 立即同步到 Windows 的图形首选项（失败只提示，不改配置：重启后还能再试）
            var ok = GpuRenderPreference.TryWriteWindowsPreference(mode, out var error);
            _renderGpuWriteError = ok ? null : error;
            NotifyRenderGpuChanged();
        }
    }

    /// <summary>选中项下面那句说明（四种模式各一句）。</summary>
    public string RenderGpuOptionDescription => ShellRenderGpuSettings.Describe(RenderGpuMode);

    /// <summary>检测到的显卡列表（DXGI 只读；远程桌面 / 无驱动时是一句「读不到」）。</summary>
    public string RenderGpuAdapterText => _renderGpuAdapterText;

    /// <summary>
    /// 设置页状态行：WPF 这次实际是硬件还是软件渲染、Windows 图形首选项里存的是什么、
    /// 以及「改了要不要重启」。每次读取都现算（打开设置页时渲染已经初始化过了）。
    /// </summary>
    public string RenderGpuStatusText
    {
        get
        {
            var parts = new List<string>
            {
                GpuRenderPreference.DescribeCurrentRenderer(),
                GpuRenderPreference.DescribeWindowsPreference(),
                RenderGpuRestartPending
                    ? "改动已保存，重启本程序后生效"
                    : "当前设置已在本次启动应用",
            };
            if (!string.IsNullOrEmpty(_renderGpuWriteError))
                parts.Add("写 Windows 图形首选项失败：" + _renderGpuWriteError);
            return string.Join("；", parts) + "。";
        }
    }

    /// <summary>设置改过、但还没重启（只有重启才生效）。</summary>
    public bool RenderGpuRestartPending
        => ShellRenderGpuSettings.RequiresRestart(RenderGpuMode, _renderGpuAppliedAtStartup);

    /// <summary>重启本程序（渲染设置 / 软件渲染开关都是「下次启动生效」）。</summary>
    public RelayCommand RestartAppCommand { get; }

    /// <summary>打开 Windows 自带的「图形设置」页面（核对 / 手动改同一份首选项）。</summary>
    public RelayCommand OpenWindowsGraphicsSettingsCommand { get; }

    private void InitializeRenderGpu()
    {
        // 正常启动时 App 已经把配置里 / Windows 里继承来的值解析成明确值了，这里直接记下「本次启动用的模式」。
        _renderGpuAppliedAtStartup = RenderGpuMode;
        _renderGpuWriteError = null;
        _renderGpuAdapterText = GpuAdapterProbe.DescribeAdapters(GpuAdapterProbe.Enumerate());
    }

    private void NotifyRenderGpuChanged()
    {
        OnPropertyChanged(nameof(RenderGpuMode));
        OnPropertyChanged(nameof(SelectedRenderGpuId));
        OnPropertyChanged(nameof(RenderGpuOptionDescription));
        OnPropertyChanged(nameof(RenderGpuRestartPending));
        OnPropertyChanged(nameof(RenderGpuStatusText));
    }

    /// <summary>「重建配置」把外壳设置改回默认后：渲染 GPU 也回到「自动」，并清掉注册表里的本程序项（写 GpuPreference=0）。</summary>
    private void ResetRenderGpu()
    {
        _shell.RenderGpu = ShellRenderGpu.Auto;
        GpuRenderPreference.TryWriteWindowsPreference(ShellRenderGpu.Auto, out _);
        _renderGpuWriteError = null;
        NotifyRenderGpuChanged();
    }

    private void RestartForRenderGpu()
    {
        _shellStore.Flush();   // 刚改的设置先落盘，新进程起来才读得到

        if (!GpuRenderPreference.TryRestart(out var error))
        {
            MessageBox.Show(
                $"重启失败：{error}\n\n请手动关闭本程序再重新打开。",
                "渲染与性能", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        YuLiangToolkit.App.App.RequestExit();
    }

    private static void OpenWindowsGraphicsSettings()
    {
        // Windows 10 1803+ 的「图形设置」；老系统 / 改过 URI 的机器退回「高级显示设置」
        foreach (var uri in new[] { "ms-settings:display-advancedgraphics", "ms-settings:display-advanced" })
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return;
            }
            catch
            {
                // 换下一个 URI 试试
            }
        }

        MessageBox.Show(
            "打不开 Windows 的图形设置页面，请手动打开：设置 → 系统 → 显示 → 图形。",
            "渲染与性能", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>设置页里背景图的状态文字（文件名 + 大小 / 没设置 / 文件丢了）。</summary>
    public string BackgroundImageInfoText
    {
        get
        {
            if (HasBackgroundImage)
            {
                var size = ShellBackgroundImage.SizeText(_shell.BackgroundImage);
                return string.IsNullOrEmpty(size)
                    ? _shell.BackgroundImage!
                    : $"{_shell.BackgroundImage}（{size}）";
            }

            return string.IsNullOrWhiteSpace(_shell.BackgroundImage)
                ? "还没有设置背景图。"
                : "背景图文件不见了（可能被手动删了），请重新选择。";
        }
    }

    /// <summary>设置页里那句提示：当前风格会不会显示背景图。</summary>
    public string BackgroundImageThemeHint => UiTheme switch
    {
        UiTheme.Daoji => "当前是「道系（墨金）」：有背景图时会显示在远山 / 金色光晕上面（会盖住道系装饰）。",
        UiTheme.CloudSky => "当前是「云间天上」：有背景图时会显示图片（会盖住云朵 / 太阳 / 月亮星空）。",
        UiTheme.Default => "当前是「默认」纯色风格：不显示背景图；切到液态玻璃 / 毛玻璃 / 亚克力 / 道系 / 云间天上就会透出来。",
        _ => "当前风格是半透明的：背景图会显示在面板后面（铺满窗口或完整显示，由上面的勾选决定）。",
    };

    /// <summary>选一张图片作为窗口背景（复制进数据目录，原图之后可以随便移动 / 删除）。</summary>
    public RelayCommand ChooseBackgroundImageCommand { get; }

    /// <summary>清除背景图（删掉数据目录里的那份副本）。</summary>
    public RelayCommand ClearBackgroundImageCommand { get; }

    private void ChooseBackgroundImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择窗口背景图",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = ShellBackgroundImage.Exists(_shell.BackgroundImage)
                ? Path.GetDirectoryName(ShellBackgroundImage.Resolve(_shell.BackgroundImage))!
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var newFileName = ShellBackgroundImage.Save(dialog.FileName);
            _shell.BackgroundImage = newFileName;
            RememberBackgroundHistory(newFileName);
            ReloadBackgroundImage();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"背景图设置失败：{ex.Message}", "背景图",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearBackgroundImage()
    {
        var oldFileName = _shell.BackgroundImage;
        if (string.IsNullOrWhiteSpace(oldFileName) && _backgroundImageSource is null) return;

        _shell.BackgroundImage = null;
        ReloadBackgroundImage();
    }

    /// <summary>
    /// 按配置重新加载背景图（启动 / 换图 / 清除 / 「重建配置」恢复默认后调用）。
    /// 文件不在了或图片损坏都当成“没有背景图”，不影响程序启动。
    /// </summary>
    private void ReloadBackgroundImage()
    {
        var path = ShellBackgroundImage.Resolve(_shell.BackgroundImage);
        var image = path is null ? null : LoadBackgroundBitmap(path);

        _backgroundImageSource = image;
        OnPropertyChanged(nameof(BackgroundImageSource));
        OnPropertyChanged(nameof(HasBackgroundImage));
        OnPropertyChanged(nameof(HasBackgroundImageSetting));
        OnPropertyChanged(nameof(BackgroundImageInfoText));
        OnPropertyChanged(nameof(BackgroundImageStretch));
        RebuildBackgroundHistory();
    }

    /// <summary>解码图片：不锁文件（OnLoad）、超过 <paramref name="maxDecodeWidth"/> 的按它缩一下，冻结后跨绑定安全。</summary>
    private static ImageSource? LoadImageBitmap(string path, int maxDecodeWidth)
    {
        try
        {
            var pixelWidth = 0;
            try
            {
                var probe = System.Windows.Media.Imaging.BitmapFrame.Create(
                    new Uri(path, UriKind.Absolute),
                    System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation
                    | System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
                    System.Windows.Media.Imaging.BitmapCacheOption.None);
                pixelWidth = probe.PixelWidth;
            }
            catch { /* 拿不到宽度就按不缩放解码（下面 EndInit 会再报错一次，由外层 catch 兜底） */ }

            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;   // 不锁源文件
            bitmap.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
            if (pixelWidth > maxDecodeWidth)
                bitmap.DecodePixelWidth = maxDecodeWidth;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;   // 损坏 / 不支持的格式：当成没有背景图
        }
    }

    private static ImageSource? LoadBackgroundBitmap(string path) => LoadImageBitmap(path, MaxBackgroundDecodeWidth);

    private static ImageSource? LoadThumbnailBitmap(string path) => LoadImageBitmap(path, 180);

    // ---------- 背景图 / 光标图历史（v0.91.0） ----------
    //
    // 背景图和自定义光标都保留所有用过的文件（不再换一张删一张），配置里各有一份文件名历史，
    // 设置页显示缩略图，点一下即可切回。历史只存文件名，真实图片在 Data\shell\background / cursor。

    /// <summary>用过的背景图（最新在前；点缩略图可切回）。</summary>
    public ObservableCollection<ImageHistoryItem> BackgroundImageHistory { get; } = new();

    /// <summary>用过的自定义光标图（最新在前；点缩略图可切回）。</summary>
    public ObservableCollection<ImageHistoryItem> CursorImageHistory { get; } = new();

    private void RememberBackgroundHistory(string? fileName)
    {
        _shell.BackgroundImageHistory ??= new();
        if (string.IsNullOrWhiteSpace(fileName)) return;
        _shell.BackgroundImageHistory.RemoveAll(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
        _shell.BackgroundImageHistory.Insert(0, fileName);
    }

    private void RememberCursorHistory(string? fileName)
    {
        _shell.CursorImageHistory ??= new();
        if (string.IsNullOrWhiteSpace(fileName)) return;
        _shell.CursorImageHistory.RemoveAll(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
        _shell.CursorImageHistory.Insert(0, fileName);
    }

    private void RebuildBackgroundHistory()
    {
        BackgroundImageHistory.Clear();
        _shell.BackgroundImageHistory ??= new();

        if (!string.IsNullOrWhiteSpace(_shell.BackgroundImage)
            && ShellBackgroundImage.Exists(_shell.BackgroundImage)
            && !_shell.BackgroundImageHistory.Contains(_shell.BackgroundImage, StringComparer.OrdinalIgnoreCase))
        {
            _shell.BackgroundImageHistory.Insert(0, _shell.BackgroundImage!);
        }

        var valid = new List<string>();
        foreach (var file in _shell.BackgroundImageHistory)
        {
            if (string.IsNullOrWhiteSpace(file) || valid.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            var path = ShellBackgroundImage.Resolve(file);
            if (path is null) continue;   // 文件被手动删了：从历史里剔掉，但不影响当前配置
            valid.Add(file);
            BackgroundImageHistory.Add(new ImageHistoryItem(
                file, LoadThumbnailBitmap(path),
                string.Equals(file, _shell.BackgroundImage, StringComparison.OrdinalIgnoreCase),
                ApplyBackgroundHistory));
        }

        if (!valid.SequenceEqual(_shell.BackgroundImageHistory, StringComparer.OrdinalIgnoreCase))
            _shell.BackgroundImageHistory = valid;
    }

    private void ApplyBackgroundHistory(string fileName)
    {
        if (ShellBackgroundImage.Resolve(fileName) is null) return;
        _shell.BackgroundImage = fileName;
        RememberBackgroundHistory(fileName);
        ReloadBackgroundImage();
    }

    private void RebuildCursorHistory()
    {
        CursorImageHistory.Clear();
        _shell.CursorImageHistory ??= new();

        if (!string.IsNullOrWhiteSpace(_shell.CustomCursorImage)
            && ShellCursorImage.Resolve(_shell.CustomCursorImage) is not null
            && !_shell.CursorImageHistory.Contains(_shell.CustomCursorImage, StringComparer.OrdinalIgnoreCase))
        {
            _shell.CursorImageHistory.Insert(0, _shell.CustomCursorImage!);
        }

        var valid = new List<string>();
        foreach (var file in _shell.CursorImageHistory)
        {
            if (string.IsNullOrWhiteSpace(file) || valid.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            var path = ShellCursorImage.Resolve(file);
            if (path is null) continue;
            valid.Add(file);
            CursorImageHistory.Add(new ImageHistoryItem(
                file, LoadThumbnailBitmap(path),
                string.Equals(file, _shell.CustomCursorImage, StringComparison.OrdinalIgnoreCase),
                ApplyCursorHistory));
        }

        if (!valid.SequenceEqual(_shell.CursorImageHistory, StringComparer.OrdinalIgnoreCase))
            _shell.CursorImageHistory = valid;
    }

    private void ApplyCursorHistory(string fileName)
    {
        if (ShellCursorImage.Resolve(fileName) is null) return;
        _shell.CustomCursorImage = fileName;
        _shell.CursorStyle = InAppCursorStyle.Custom;
        _shell.UseInAppCursor = true;
        RememberCursorHistory(fileName);
        ReloadCustomCursorImage();
        OnPropertyChanged(nameof(SelectedCursorStyleId));
        OnPropertyChanged(nameof(CursorStyleDescription));
        OnPropertyChanged(nameof(UseInAppCursor));
        OnPropertyChanged(nameof(InAppCursorKind));
    }
}
