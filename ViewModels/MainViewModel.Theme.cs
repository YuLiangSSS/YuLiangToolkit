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
    // ---------- 界面风格 / 外观模式 / 配色（v0.25.0 起；v0.90.0 扩到六套 + 深浅色 + 配色） ----------

    /// <summary>开发 / 截图用的临时主题覆盖（<c>YLT_THEME=dao</c>）；只影响本次运行、不写配置。</summary>
    private ThemeMode? _appearanceModeOverride;

    /// <summary>开发 / 截图用的临时配色覆盖（<c>YLT_PALETTE=teal</c>）。</summary>
    private string? _paletteOverride;

    /// <summary>「跟随系统」时定时看 Windows 应用模式有没有变（2 秒一次，只在 System 模式跑）。</summary>
    private readonly DispatcherTimer _systemThemeTimer;

    /// <summary>标题栏日期时间的刷新计时器（每秒一次；窗口关掉时停）。</summary>
    private readonly DispatcherTimer _titleBarClockTimer;

    private bool _syncingPalette;

    /// <summary>
    /// 当前界面主题（读写 <see cref="ShellConfig.UiTheme"/>，由 <see cref="ToolConfigStore"/> 自动落盘）。
    /// 真正的换肤由 <see cref="ApplyTheme"/> → <see cref="ThemeManager.Apply"/> 完成。
    /// </summary>
    public UiTheme UiTheme => _themeOverride ?? _shell.UiTheme;

    /// <summary>设置窗口「默认」单选按钮（五选一，只处理 true）。</summary>
    public bool DefaultThemeSelected
    {
        get => UiTheme == UiTheme.Default;
        set { if (value) SelectUiTheme(UiTheme.Default); }
    }

    /// <summary>设置窗口「液态玻璃」单选按钮。</summary>
    public bool LiquidGlassThemeSelected
    {
        get => UiTheme == UiTheme.LiquidGlass;
        set { if (value) SelectUiTheme(UiTheme.LiquidGlass); }
    }

    /// <summary>设置窗口「毛玻璃」单选按钮（v0.43.0）。</summary>
    public bool FrostedGlassThemeSelected
    {
        get => UiTheme == UiTheme.FrostedGlass;
        set { if (value) SelectUiTheme(UiTheme.FrostedGlass); }
    }

    /// <summary>设置窗口「亚克力」单选按钮（v0.43.0）。</summary>
    public bool AcrylicThemeSelected
    {
        get => UiTheme == UiTheme.Acrylic;
        set { if (value) SelectUiTheme(UiTheme.Acrylic); }
    }

    /// <summary>设置窗口「道系（墨金）」单选按钮（v0.89.0，参考道阶表）。</summary>
    public bool DaojiThemeSelected
    {
        get => UiTheme == UiTheme.Daoji;
        set { if (value) SelectUiTheme(UiTheme.Daoji); }
    }

    /// <summary>设置窗口「云间天上」单选按钮（v0.90.0）。</summary>
    public bool CloudSkyThemeSelected
    {
        get => UiTheme == UiTheme.CloudSky;
        set { if (value) SelectUiTheme(UiTheme.CloudSky); }
    }

    /// <summary>当前实际是不是浅色（云间天上用它切白天 / 夜晚装饰）。</summary>
    public bool IsLightMode => ThemeManager.CurrentIsLight;

    /// <summary>当前风格是不是半透明玻璃（液态玻璃 / 毛玻璃 / 亚克力）；道系是纯色 + 装饰背景。</summary>
    public bool IsTranslucentTheme => ThemeManager.HasTranslucentSurface(UiTheme);

    /// <summary>主窗口要不要显示最底下的背景层（背景图 / 底色 / 道系远山 / 光晕）。默认纯色 = false。</summary>
    public bool ShowBackdrop => ThemeManager.UsesBackdrop(UiTheme);

    // ---------- 外观模式（深色 / 浅色 / 跟随系统） ----------

    /// <summary>当前外观模式（读写 <c>Config\shell\config.json</c> 的 themeMode）。</summary>
    public ThemeMode CurrentThemeMode => _appearanceModeOverride ?? _shell.AppearanceMode;

    /// <summary>设置页「深色」单选。</summary>
    public bool DarkModeSelected
    {
        get => CurrentThemeMode == ThemeMode.Dark;
        set { if (value) SelectThemeMode(ThemeMode.Dark); }
    }

    /// <summary>设置页「浅色」单选。</summary>
    public bool LightModeSelected
    {
        get => CurrentThemeMode == ThemeMode.Light;
        set { if (value) SelectThemeMode(ThemeMode.Light); }
    }

    /// <summary>设置页「跟随系统」单选。</summary>
    public bool SystemModeSelected
    {
        get => CurrentThemeMode == ThemeMode.System;
        set { if (value) SelectThemeMode(ThemeMode.System); }
    }

    /// <summary>外观模式下面的状态文案（跟随系统时带当前实际深浅）。</summary>
    public string ThemeModeHint => SystemThemeMode.Describe(CurrentThemeMode);

    private void SelectThemeMode(ThemeMode mode)
    {
        _appearanceModeOverride = null;
        if (_shell.AppearanceMode != mode) _shell.AppearanceMode = mode;

        EnsureSystemThemeTimer();
        ApplyTheme(force: true);
        NotifyUiThemeChanged();
    }

    private void EnsureSystemThemeTimer()
    {
        if (CurrentThemeMode == ThemeMode.System)
        {
            if (!_systemThemeTimer.IsEnabled) _systemThemeTimer.Start();
        }
        else
        {
            _systemThemeTimer.Stop();
        }
    }

    private void OnSystemThemeTimerTick(object? sender, EventArgs e)
    {
        if (CurrentThemeMode != ThemeMode.System)
        {
            _systemThemeTimer.Stop();
            return;
        }

        var wantLight = SystemThemeMode.IsLight();
        if (wantLight == ThemeManager.CurrentIsLight) return;

        ApplyTheme(force: true);
        OnPropertyChanged(nameof(ThemeModeHint));
    }

    // ---------- 配色方案（只作用于「默认」风格） ----------

    /// <summary>设置页的配色卡片（预设 + 自定义；默认选中哪张由配置决定）。</summary>
    public IReadOnlyList<ThemePaletteOption> PaletteOptions { get; private set; } = Array.Empty<ThemePaletteOption>();

    /// <summary>「自定义」那张卡片（三个色块会跟着拾色器更新）。</summary>
    public ThemePaletteOption CustomPaletteOption { get; private set; } = null!;

    /// <summary>当前选中的配色 Id（custom / default / teal / …）。</summary>
    public string CurrentPaletteId
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_paletteOverride)) return _paletteOverride!;
            return _shell.PaletteId;
        }
    }

    /// <summary>当前配色方案（给 ThemeManager 生成 token 用）。</summary>
    public ThemePalette CurrentPalette => BuildCurrentPalette();

    /// <summary>当前是不是「自定义配色」（设置页展开三个拾色器，且提示自定义只对默认风格生效）。</summary>
    public bool IsCustomPaletteSelected => string.Equals(CurrentPaletteId, ThemePalette.CustomId,
        StringComparison.OrdinalIgnoreCase);

    /// <summary>自定义配色主色（双向绑拾色器）。</summary>
    public Color CustomAccentColor
    {
        get => ThemePaletteBuilder.FromHex(_shell.CustomAccentColor, ThemePalette.Default.AccentDark);
        set => SetCustomColor(value, nameof(CustomAccentColor),
            () => _shell.CustomAccentColor, hex => _shell.CustomAccentColor = hex);
    }

    /// <summary>自定义配色的深色模式底色。</summary>
    public Color CustomDarkBackgroundColor
    {
        get => ThemePaletteBuilder.FromHex(_shell.CustomDarkBackground, ThemePalette.Default.DarkBackground);
        set => SetCustomColor(value, nameof(CustomDarkBackgroundColor),
            () => _shell.CustomDarkBackground, hex => _shell.CustomDarkBackground = hex);
    }

    /// <summary>自定义配色的浅色模式底色。</summary>
    public Color CustomLightBackgroundColor
    {
        get => ThemePaletteBuilder.FromHex(_shell.CustomLightBackground, ThemePalette.Default.LightBackground);
        set => SetCustomColor(value, nameof(CustomLightBackgroundColor),
            () => _shell.CustomLightBackground, hex => _shell.CustomLightBackground = hex);
    }

    private void SetCustomColor(Color color, string propertyName, Func<string> read, Action<string> write)
    {
        var hex = ThemePaletteBuilder.ToHex(color);
        if (string.Equals(read(), hex, StringComparison.OrdinalIgnoreCase)) return;
        write(hex);
        OnPropertyChanged(propertyName);
        UpdateCustomPaletteOption();

        if (IsCustomPaletteSelected) ApplyTheme(force: true);
    }

    private void InitializeThemePalettes()
    {
        var selectedId = ResolvePaletteId();
        // 截图 / 调试用的 YLT_PALETTE 只是本次运行的覆盖，别把临时 Id 写进用户配置
        if (string.IsNullOrWhiteSpace(_paletteOverride)
            && !string.Equals(_shell.PaletteId, selectedId, StringComparison.OrdinalIgnoreCase))
        {
            _shell.PaletteId = selectedId;
        }

        var options = ThemePalette.Presets
            .Select(palette => new ThemePaletteOption(palette,
                string.Equals(palette.Id, selectedId, StringComparison.OrdinalIgnoreCase), SelectPalette))
            .ToList();

        CustomPaletteOption = new ThemePaletteOption(BuildCustomPalette(),
            string.Equals(selectedId, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase), SelectPalette);
        options.Add(CustomPaletteOption);
        PaletteOptions = options;
    }

    private string ResolvePaletteId()
    {
        var id = CurrentPaletteId;
        if (string.Equals(id, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase))
            return ThemePalette.CustomId;
        return ThemePalette.Find(id)?.Id ?? ThemePalette.Default.Id;
    }

    private ThemePalette BuildCurrentPalette()
    {
        var id = CurrentPaletteId;
        if (string.Equals(id, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase))
        {
            return ThemePalette.CreateCustom(
                CustomAccentColor, CustomDarkBackgroundColor, CustomLightBackgroundColor);
        }
        return ThemePalette.Find(id) ?? ThemePalette.Default;
    }

    private ThemePalette BuildCustomPalette() => ThemePalette.CreateCustom(
        CustomAccentColor, CustomDarkBackgroundColor, CustomLightBackgroundColor);

    private void UpdateCustomPaletteOption() => CustomPaletteOption?.UpdatePalette(BuildCustomPalette());

    /// <summary>用户点了一张配色卡片：写配置 → 重建侧栏配色预览 → 立即换肤。</summary>
    private void SelectPalette(string id)
    {
        if (_syncingPalette) return;
        _paletteOverride = null;
        var resolved = string.Equals(id, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase)
            ? ThemePalette.CustomId
            : ThemePalette.Find(id)?.Id ?? ThemePalette.Default.Id;
        if (!string.Equals(_shell.PaletteId, resolved, StringComparison.OrdinalIgnoreCase))
            _shell.PaletteId = resolved;

        _syncingPalette = true;
        try
        {
            foreach (var option in PaletteOptions)
                option.IsSelected = string.Equals(option.Id, resolved, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _syncingPalette = false;
        }

        UpdateCustomPaletteOption();
        ApplyTheme(force: true);
        NotifyPaletteChanged();
    }

    /// <summary>换主题 / 外观模式 / 配色都走这里：把当前选择交给 ThemeManager 重建主题字典。</summary>
    public void ApplyTheme(bool force = true)
    {
        ThemeManager.Apply(UiTheme, CurrentThemeMode, BuildCurrentPalette(), force);
        OnPropertyChanged(nameof(IsLightMode));
        OnPropertyChanged(nameof(IsTranslucentTheme));
        OnPropertyChanged(nameof(ShowBackdrop));
        OnPropertyChanged(nameof(BackgroundImageBlurRadius));
        OnPropertyChanged(nameof(BackgroundImageThemeHint));
        OnPropertyChanged(nameof(ThemeModeHint));
        // 光标深浅 auto 跟外观模式：跟随系统深浅时这里也要通知，否则自绘光标要等下一次改设置才换色。
        OnPropertyChanged(nameof(InAppCursorToneIsDark));
        // 主题换掉后，右键菜单的「自动」材质 / 有无模糊要重新算（不透明主题自动关闭）。
        SyncContextMenuEffects();
    }

    /// <summary>
    /// 用户点击「换主题」：清掉调试覆盖 → 写配置（自动落盘）→ 立即切换界面。
    /// 六套主题都走这一条，单选按钮的 bool 属性只处理 true（WPF 取消选中时会传 false）。
    /// </summary>
    private void SelectUiTheme(UiTheme theme)
    {
        _themeOverride = null;
        if (_shell.UiTheme != theme) _shell.UiTheme = theme;

        ApplyTheme(force: true);
        NotifyUiThemeChanged();
    }

    /// <summary>换主题 / 外观模式 / 配色 / 重建配置后，把所有相关绑定值一次通知到位。</summary>
    private void NotifyUiThemeChanged()
    {
        OnPropertyChanged(nameof(UiTheme));
        OnPropertyChanged(nameof(DefaultThemeSelected));
        OnPropertyChanged(nameof(LiquidGlassThemeSelected));
        OnPropertyChanged(nameof(FrostedGlassThemeSelected));
        OnPropertyChanged(nameof(AcrylicThemeSelected));
        OnPropertyChanged(nameof(DaojiThemeSelected));
        OnPropertyChanged(nameof(CloudSkyThemeSelected));
        OnPropertyChanged(nameof(IsTranslucentTheme));
        OnPropertyChanged(nameof(IsLightMode));
        OnPropertyChanged(nameof(ShowBackdrop));
        OnPropertyChanged(nameof(BackgroundImageBlurRadius));
        OnPropertyChanged(nameof(BackgroundImageThemeHint));
        OnPropertyChanged(nameof(InAppCursorKind));
        OnPropertyChanged(nameof(InAppCursorToneIsDark));

        OnPropertyChanged(nameof(CurrentThemeMode));
        OnPropertyChanged(nameof(DarkModeSelected));
        OnPropertyChanged(nameof(LightModeSelected));
        OnPropertyChanged(nameof(SystemModeSelected));
        OnPropertyChanged(nameof(ThemeModeHint));

        NotifyPaletteChanged();
        NotifyContextMenuChanged();
    }

    private void NotifyPaletteChanged()
    {
        OnPropertyChanged(nameof(CurrentPaletteId));
        OnPropertyChanged(nameof(CurrentPalette));
        OnPropertyChanged(nameof(PaletteOptions));
        OnPropertyChanged(nameof(IsCustomPaletteSelected));
    }
}
