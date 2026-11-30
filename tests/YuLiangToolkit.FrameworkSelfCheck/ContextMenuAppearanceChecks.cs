using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.Themes;

namespace YuLiangToolkit.FrameworkSelfCheck;

/// <summary>
/// 右键菜单外观的纯逻辑自检（v1.50.x，<c>shell</c> 分组）：
/// 模糊选项清单 / Id 往返 / 自动跟随主题 / 不透明主题自动关闭 / 模糊度范围 / 动画选项 / 配置默认值。
/// 不打开任何 ContextMenu，不依赖 WPF Application。
/// </summary>
internal static class ContextMenuAppearanceChecks
{
    private delegate void CheckFn(string name, bool ok, string detail = "");
    public static void Run(Action<string, bool, string> check, Action<string, bool> plain)
    {
        _ = plain;

        void Check(string name, bool ok, string detail = "") => check("[右键菜单] " + name, ok, detail);

        CheckOptions(Check);
        CheckResolution(Check);
        CheckBlurRange(Check);
        CheckAnimation(Check);
        CheckConfigDefaults(Check);
    }

    private static void CheckOptions(CheckFn check)
    {
        var options = ContextMenuAppearanceSettings.BlurOptions;
        check("模糊选项共 5 个（自动 / 关闭 / 液态玻璃 / 毛玻璃 / 亚克力）",
            options.Count == 5,
            string.Join(",", options.Select(option => option.Id)));
        check("第一项是「自动（跟随界面主题）」",
            options[0].Id == ContextMenuAppearanceSettings.AutoBlurId
            && options[0].Name.Contains("自动", StringComparison.Ordinal));
        check("选项 Id 唯一、名称与说明都不为空",
            options.Select(option => option.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == options.Count
            && options.All(option => !string.IsNullOrWhiteSpace(option.Name)
                                     && !string.IsNullOrWhiteSpace(option.Description)));

        var styles = Enum.GetValues<ContextMenuBlurStyle>();
        check("每个模糊枚举都能映射到唯一 Id 并解析回来",
            styles.Length == 5
            && styles.Select(ContextMenuAppearanceSettings.IdOf)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() == styles.Length
            && styles.All(style =>
            {
                var id = ContextMenuAppearanceSettings.IdOf(style);
                return ContextMenuAppearanceSettings.TryParseBlurId(id, out var parsed) && parsed == style;
            }));

        check("未知 / 空 Id 解析失败（脏配置不会乱改材质），ParseBlurId 退回自动",
            !ContextMenuAppearanceSettings.TryParseBlurId(null, out _)
            && !ContextMenuAppearanceSettings.TryParseBlurId("bogus", out _)
            && ContextMenuAppearanceSettings.ParseBlurId("bogus") == ContextMenuBlurStyle.Auto
            && ContextMenuAppearanceSettings.ParseBlurId("  ") == ContextMenuBlurStyle.Auto);
    }

    private static void CheckResolution(CheckFn check)
    {
        check("自动：液态玻璃 → 液态玻璃材质",
            ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.Auto, UiTheme.LiquidGlass) == ContextMenuBlurStyle.LiquidGlass);
        check("自动：毛玻璃 → 毛玻璃材质",
            ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.Auto, UiTheme.FrostedGlass) == ContextMenuBlurStyle.FrostedGlass);
        check("自动：亚克力 → 亚克力材质",
            ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.Auto, UiTheme.Acrylic) == ContextMenuBlurStyle.Acrylic);

        check("不透明主题（默认 / 道系 / 云间天上）自动关闭模糊",
            ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.Auto, UiTheme.Default) == ContextMenuBlurStyle.None
            && ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.LiquidGlass, UiTheme.Daoji) == ContextMenuBlurStyle.None
            && ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.Acrylic, UiTheme.CloudSky) == ContextMenuBlurStyle.None);

        check("手动选「关闭」时不模糊",
            ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.None, UiTheme.LiquidGlass) == ContextMenuBlurStyle.None);
        check("手动选毛玻璃时，即使当前是液态玻璃也照样用毛玻璃材质",
            ContextMenuAppearanceSettings.ResolveBlurStyle(
                ContextMenuBlurStyle.FrostedGlass, UiTheme.LiquidGlass) == ContextMenuBlurStyle.FrostedGlass);
        check("说明文案：不透明主题会明确说「自动不生效」",
            ContextMenuAppearanceSettings.DescribeBlur(ContextMenuBlurStyle.LiquidGlass, UiTheme.Default)
                .Contains("自动不生效", StringComparison.Ordinal));
        check("说明文案：自动 + 液态玻璃会显示实际材质",
            ContextMenuAppearanceSettings.DescribeBlur(ContextMenuBlurStyle.Auto, UiTheme.LiquidGlass)
                .Contains("液态玻璃", StringComparison.Ordinal));
    }

    private static void CheckBlurRange(CheckFn check)
    {
        check("模糊度范围是 0~60 px、步进 1",
            ContextMenuAppearanceSettings.BlurRadiusRange.Minimum == 0
            && ContextMenuAppearanceSettings.BlurRadiusRange.Maximum == 60
            && ContextMenuAppearanceSettings.BlurRadiusRange.Step == 1);
        check("默认模糊度 = 18 px",
            ContextMenuAppearanceSettings.DefaultBlurRadius == 18);
        check("越界 / NaN 模糊度被夹进 0~60",
            ContextMenuAppearanceSettings.ClampBlurRadius(-5) == 0
            && ContextMenuAppearanceSettings.ClampBlurRadius(1000) == 60
            && ContextMenuAppearanceSettings.ClampBlurRadius(double.NaN) == 0);
    }

    private static void CheckAnimation(CheckFn check)
    {
        var options = ContextMenuAppearanceSettings.AnimationOptions;
        check("出现效果只有两项（默认 / 滑出）",
            options.Count == 2
            && options[0].Id == ContextMenuAppearanceSettings.DefaultAnimationId
            && options[1].Id == ContextMenuAppearanceSettings.SlideAnimationId);
        check("出现效果 Id 往返正确",
            ContextMenuAppearanceSettings.ParseAnimationId("slide") == ContextMenuAnimationStyle.Slide
            && ContextMenuAppearanceSettings.ParseAnimationId("default") == ContextMenuAnimationStyle.Default
            && ContextMenuAppearanceSettings.ParseAnimationId("unknown") == ContextMenuAnimationStyle.Default
            && ContextMenuAppearanceSettings.IdOf(ContextMenuAnimationStyle.Slide)
                == ContextMenuAppearanceSettings.SlideAnimationId);
        check("滑出说明提到「滑」与「展开」，并说明按空间决定方向",
            ContextMenuAppearanceSettings.DescribeAnimation(ContextMenuAnimationStyle.Slide)
                .Contains("滑", StringComparison.Ordinal)
            && ContextMenuAppearanceSettings.DescribeAnimation(ContextMenuAnimationStyle.Slide)
                .Contains("展开", StringComparison.Ordinal)
            && ContextMenuAppearanceSettings.DescribeAnimation(ContextMenuAnimationStyle.Slide)
                .Contains("空间", StringComparison.Ordinal));

        check("展开锚点：鼠标在菜单顶部 / 底部 / 中间 → 0 / 1 / 0.5",
            ContextMenuAppearanceSettings.ResolveExpandOrigin(600, 1080, 0) == 0
            && ContextMenuAppearanceSettings.ResolveExpandOrigin(600, 1080, 600) == 1
            && Math.Abs(ContextMenuAppearanceSettings.ResolveExpandOrigin(600, 1080, 300) - 0.5) < 0.001);
        check("展开锚点：菜单接近整个屏幕高时固定从顶部展开；NaN / 0 高度也安全",
            ContextMenuAppearanceSettings.ResolveExpandOrigin(1070, 1080, 1000) == 0
            && ContextMenuAppearanceSettings.ResolveExpandOrigin(0, 1080, 100) == 0
            && ContextMenuAppearanceSettings.ResolveExpandOrigin(600, 1080, double.NaN) == 0);
    }

    private static void CheckConfigDefaults(CheckFn check)
    {
        var config = new ShellConfig();
        check("ShellConfig 默认：右键菜单模糊=自动、模糊度 18、出现效果=默认",
            config.ContextMenuBlur == ContextMenuBlurStyle.Auto
            && config.ContextMenuBlurRadius == ContextMenuAppearanceSettings.DefaultBlurRadius
            && config.ContextMenuAnimation == ContextMenuAnimationStyle.Default);
    }
}

