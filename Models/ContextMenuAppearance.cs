using YuLiangToolkit.App.Themes;
using YuLiangToolkit.Core.Effects;

namespace YuLiangToolkit.App.Models;

/// <summary>
/// 右键菜单的模糊材质（「主页设置 → 右键菜单」，v1.50.x）。
/// <para><see cref="Auto"/> = 跟随当前界面主题：液态玻璃 / 毛玻璃 / 亚克力分别用各自的材质；
/// 纯色 / 道系 / 云间天上这些不带透明面板的主题自动关闭模糊。也可以手动强制一套材质，
/// 但只有半透明界面主题才真正生效（<see cref="ContextMenuAppearanceSettings.ResolveBlurStyle"/> 统一判定）。</para>
/// </summary>
public enum ContextMenuBlurStyle
{
    /// <summary>自动：跟随当前界面主题（默认）。</summary>
    Auto,

    /// <summary>关闭：不做额外模糊，保持菜单原来的背景。</summary>
    None,

    /// <summary>液态玻璃：清透的白玻璃 + 彩色底透出，模糊较轻。</summary>
    LiquidGlass,

    /// <summary>毛玻璃：奶白磨砂，模糊较重。</summary>
    FrostedGlass,

    /// <summary>亚克力：深紫蓝着色 + 轻模糊 + 细小颗粒感。</summary>
    Acrylic,
}

/// <summary>
/// 右键菜单的出现效果（「主页设置 → 右键菜单」）。
/// </summary>
public enum ContextMenuAnimationStyle
{
    /// <summary>默认：完全沿用 WPF / 系统原生的弹出方式，不额外加动画。</summary>
    Default,

    /// <summary>滑出：菜单从上往下轻滑 + 淡入，像从父界面里滑出来。</summary>
    Slide,
}

/// <summary>「右键菜单模糊」下拉框的一项（Id 是稳定取值，Name / Description 是界面文案）。</summary>
public sealed record ContextMenuBlurOption(string Id, string Name, string Description);

/// <summary>「右键菜单出现效果」下拉框的一项。</summary>
public sealed record ContextMenuAnimationOption(string Id, string Name, string Description);

/// <summary>
/// 右键菜单外观的纯逻辑（v1.50.x）：下拉框清单 / Id 解析 / 自动材质映射 / 模糊度范围与文案。
/// 渲染层 <c>Views/ContextMenuEffects.cs</c> 只消费这里算好的结果，设置页也只绑这里。
/// </summary>
public static class ContextMenuAppearanceSettings
{
    public const string AutoBlurId = "auto";
    public const string NoneBlurId = "none";
    public const string LiquidGlassBlurId = "liquid-glass";
    public const string FrostedGlassBlurId = "frosted-glass";
    public const string AcrylicBlurId = "acrylic";

    public const string DefaultAnimationId = "default";
    public const string SlideAnimationId = "slide";

    /// <summary>右键菜单模糊度默认值（px）。</summary>
    public const double DefaultBlurRadius = 18.0;

    /// <summary>模糊度范围：0 = 关闭模糊，60 = 很朦胧；1 px 一档。</summary>
    public static CursorEffectRange BlurRadiusRange { get; } = new(0.0, 60.0, 1.0);

    /// <summary>模糊材质下拉框（顺序 = 显示顺序）。</summary>
    public static IReadOnlyList<ContextMenuBlurOption> BlurOptions { get; } = new[]
    {
        new ContextMenuBlurOption(AutoBlurId, "自动（跟随界面主题）",
            "按当前界面主题自动匹配：液态玻璃 / 毛玻璃 / 亚克力各用同款材质；纯色等不透明主题自动关闭模糊。"),
        new ContextMenuBlurOption(NoneBlurId, "关闭（不模糊）",
            "右键菜单保持原来的主题背景，不额外加模糊。"),
        new ContextMenuBlurOption(LiquidGlassBlurId, "液态玻璃",
            "清透的白玻璃 + 彩色底透出，模糊较轻，适合液态玻璃风格。"),
        new ContextMenuBlurOption(FrostedGlassBlurId, "毛玻璃",
            "奶白磨砂质感，模糊较重，菜单和父窗口内容分得更开。"),
        new ContextMenuBlurOption(AcrylicBlurId, "亚克力",
            "深紫蓝着色 + 轻模糊，类似 Win11 亚克力，适合深色界面。"),
    };

    /// <summary>出现效果下拉框（只有默认 / 滑出两种）。</summary>
    public static IReadOnlyList<ContextMenuAnimationOption> AnimationOptions { get; } = new[]
    {
        new ContextMenuAnimationOption(DefaultAnimationId, "默认（系统原生）",
            "不改变 WPF 原生的右键菜单弹出方式。"),
        new ContextMenuAnimationOption(SlideAnimationId, "滑出（按空间展开）",
            "菜单按可用空间决定展开方向：鼠标在上方时从顶部向下展开；菜单被翻到鼠标上方时从底部向上展开；菜单被夹在中间时从鼠标位置向上下两边展开；菜单太高时从顶部向下展开。"),
    };

    /// <summary>把模糊材质的枚举转成下拉框 Id。</summary>
    public static string IdOf(ContextMenuBlurStyle style) => style switch
    {
        ContextMenuBlurStyle.None => NoneBlurId,
        ContextMenuBlurStyle.LiquidGlass => LiquidGlassBlurId,
        ContextMenuBlurStyle.FrostedGlass => FrostedGlassBlurId,
        ContextMenuBlurStyle.Acrylic => AcrylicBlurId,
        _ => AutoBlurId,
    };

    /// <summary>下拉框 Id → 模糊材质；未知 / 空值返回 <see cref="ContextMenuBlurStyle.Auto"/>。</summary>
    public static ContextMenuBlurStyle ParseBlurId(string? id)
        => TryParseBlurId(id, out var style) ? style : ContextMenuBlurStyle.Auto;

    /// <summary>下拉框 Id → 模糊材质；未知 / 空值返回 false（绑定层脏值时不改配置）。</summary>
    public static bool TryParseBlurId(string? id, out ContextMenuBlurStyle style)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case AutoBlurId:
                style = ContextMenuBlurStyle.Auto;
                return true;
            case NoneBlurId:
                style = ContextMenuBlurStyle.None;
                return true;
            case LiquidGlassBlurId:
                style = ContextMenuBlurStyle.LiquidGlass;
                return true;
            case FrostedGlassBlurId:
                style = ContextMenuBlurStyle.FrostedGlass;
                return true;
            case AcrylicBlurId:
                style = ContextMenuBlurStyle.Acrylic;
                return true;
            default:
                style = ContextMenuBlurStyle.Auto;
                return false;
        }
    }

    /// <summary>出现效果枚举 → 下拉框 Id。</summary>
    public static string IdOf(ContextMenuAnimationStyle style)
        => style == ContextMenuAnimationStyle.Slide ? SlideAnimationId : DefaultAnimationId;

    /// <summary>出现效果下拉框 Id → 枚举；未知 / 空值返回默认。</summary>
    public static ContextMenuAnimationStyle ParseAnimationId(string? id)
        => string.Equals(id?.Trim(), SlideAnimationId, StringComparison.OrdinalIgnoreCase)
            ? ContextMenuAnimationStyle.Slide
            : ContextMenuAnimationStyle.Default;

    /// <summary>
    /// 算出当前真正要用的右键菜单材质：
    /// 只有液态玻璃 / 毛玻璃 / 亚克力这三套半透明界面才允许模糊；其它主题一律 <see cref="ContextMenuBlurStyle.None"/>。
    /// 自动模式会按当前主题选同款材质。
    /// </summary>
    public static ContextMenuBlurStyle ResolveBlurStyle(ContextMenuBlurStyle selected, UiTheme theme)
    {
        if (!ThemeManager.HasTranslucentSurface(theme)) return ContextMenuBlurStyle.None;
        if (selected != ContextMenuBlurStyle.Auto) return selected;

        return theme switch
        {
            UiTheme.LiquidGlass => ContextMenuBlurStyle.LiquidGlass,
            UiTheme.FrostedGlass => ContextMenuBlurStyle.FrostedGlass,
            UiTheme.Acrylic => ContextMenuBlurStyle.Acrylic,
            _ => ContextMenuBlurStyle.None,
        };
    }

    /// <summary>当前主题 + 选择下的说明文案（设置页显示在 ComboBox 下方）。</summary>
    public static string DescribeBlur(ContextMenuBlurStyle selected, UiTheme theme)
    {
        if (!ThemeManager.HasTranslucentSurface(theme))
        {
            return $"当前界面是「{ThemeManager.DisplayName(theme)}」：它没有半透明面板，右键菜单模糊自动不生效；"
                   + "切到液态玻璃 / 毛玻璃 / 亚克力后，这里的选择会立即恢复。";
        }

        if (selected == ContextMenuBlurStyle.None)
            return "已关闭右键菜单模糊：菜单仍使用主题原本的半透明背景。";

        var resolved = ResolveBlurStyle(selected, theme);
        var source = selected == ContextMenuBlurStyle.Auto ? "自动跟随界面主题" : "手动指定";
        return $"{source}：当前实际使用「{BlurName(resolved)}」材质；模糊度在下面调整。";
    }

    /// <summary>模糊材质的中文名（未知按关闭处理）。</summary>
    public static string BlurName(ContextMenuBlurStyle style) => style switch
    {
        ContextMenuBlurStyle.LiquidGlass => "液态玻璃",
        ContextMenuBlurStyle.FrostedGlass => "毛玻璃",
        ContextMenuBlurStyle.Acrylic => "亚克力",
        ContextMenuBlurStyle.None => "关闭",
        _ => "自动",
    };

    /// <summary>把模糊度夹进 0~60 px，手改配置写了 NaN / 超大值也不会让渲染层崩。</summary>
    public static double ClampBlurRadius(double value) => BlurRadiusRange.Clamp(value);

    /// <summary>模糊度滑块的说明文案。</summary>
    public static string DescribeBlurRadius()
        => "右键菜单背景的模糊半径：0 = 不模糊，越大越朦胧（默认 18 px，范围 0~60）。只影响菜单背景，菜单文字和悬停高亮始终清晰。";

    /// <summary>
    /// 算「滑出展开」的锚点比例（0 = 菜单顶部，1 = 菜单底部）：
    /// 鼠标在菜单里的纵向位置 / 菜单高度；菜单高到接近整个屏幕时固定顶部（返回 0）。
    /// 设置页 / 自检用它验证不同鼠标位置下的展开方向，渲染层不再自己重写一套判断。
    /// </summary>
    public static double ResolveExpandOrigin(double menuHeight, double screenHeight, double mouseY)
    {
        if (menuHeight <= 0 || screenHeight <= 0) return 0;
        if (menuHeight >= screenHeight * 0.98) return 0;
        if (double.IsNaN(mouseY) || double.IsInfinity(mouseY)) return 0;
        return Math.Clamp(mouseY / menuHeight, 0, 1);
    }

    /// <summary>出现效果的说明文案。</summary>
    public static string DescribeAnimation(ContextMenuAnimationStyle style)
        => style == ContextMenuAnimationStyle.Slide
            ? "滑出：按菜单可用空间从顶部 / 底部或鼠标位置向两端展开（约 0.24 秒），不是整体平移或淡入；只影响打开。"
            : "默认：保持 WPF / 系统原生的右键菜单弹出方式，不额外加动画。";
}
