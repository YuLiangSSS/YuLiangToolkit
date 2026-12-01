using YuLiangToolkit.App.Themes;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Effects;
using YuLiangToolkit.Core.Input;
using YuLiangToolkit.Core.Mvvm;

namespace YuLiangToolkit.App.Models;

/// <summary>主页功能卡片的排序方式（存在 <c>Config\shell\config.json</c>，重启后保持）。</summary>
public enum ToolSortMode
{
    /// <summary>默认顺序：按 <see cref="YuLiangToolkit.Core.Tools.ITool.Order"/>，即作者排的优先级。</summary>
    Default,

    /// <summary>最近使用：刚打开过的功能排最前面（从未用过的排最后）。</summary>
    RecentlyUsed,

    /// <summary>名称 A→Z（中文按当前系统区域的拼音顺序）。</summary>
    NameAsc,

    /// <summary>名称 Z→A。</summary>
    NameDesc,

    /// <summary>按分类归堆，同分类内再按默认优先级。</summary>
    Category,
}

/// <summary>点主窗口右上角 × 时的行为（存在 <c>Config\shell\config.json</c>，重启后保持）。</summary>
public enum ShellCloseAction
{
    /// <summary>关闭应用（默认，和以前一样）。</summary>
    Exit,

    /// <summary>最小化到任务栏右侧的托盘：窗口藏起来，应用继续在后台运行。</summary>
    MinimizeToTray,
}

/// <summary>
/// 程序外壳（主页 / 导航）自己的配置 → <c>Config\shell\config.json</c>。
///
/// <para>外壳也算一个“功能”，所以同样用 <see cref="ToolConfig"/>：改一下就自动落盘。
/// 这里存主页排序偏好，以及每个功能上次被打开的时间（“最近使用”排序的依据，
/// 也顺便让你在卡片上看到“3 天前用过”）。</para>
/// </summary>
public sealed class ShellConfig : ToolConfig
{
    /// <summary>主页排序方式。</summary>
    public ToolSortMode SortMode { get; set; } = ToolSortMode.Default;

    // ---------- 标题栏日期时间（v1.46.0，主页设置 → 日期时间显示） ----------

    private bool _showTitleBarDate = true;

    /// <summary>标题栏右上角是否显示**日期**（默认开）。</summary>
    public bool ShowTitleBarDate
    {
        get => _showTitleBarDate;
        set => _showTitleBarDate = value;
    }

    private bool _showTitleBarTime = true;

    /// <summary>标题栏右上角是否显示**时间**（默认开）。两个都关 = 整块隐藏。</summary>
    public bool ShowTitleBarTime
    {
        get => _showTitleBarTime;
        set => _showTitleBarTime = value;
    }

    // ---------- 全局快捷键：分步等待时长（v1.45.0，主页设置 → 快捷键） ----------
    //
    // 全程序统一一份，不放在各工具配置里：用户按第一步时不会去想「这是哪个工具的等待时长」。
    // 存在外壳配置里，启动时写进 GlobalShortcutEngine.SequenceTimeout。

    private int _shortcutSequenceTimeoutMs = ShortcutTiming.DefaultSequenceTimeoutMs;

    /// <summary>
    /// 分步快捷键两步之间等多久（毫秒）。<b>0 = 不限时</b>（按下第一步后一直等到按对或按错为止）。
    /// <para>非 0 时夹到 500 ~ 30000ms。默认 5000（5 秒）。</para>
    /// </summary>
    public int ShortcutSequenceTimeoutMs
    {
        get => _shortcutSequenceTimeoutMs;
        set => _shortcutSequenceTimeoutMs = value <= 0 ? 0 : Math.Clamp(value, 500, 30000);
    }

    /// <summary>功能 Id → 上次打开时间（本地时间）。</summary>
    public Dictionary<string, DateTime> LastUsed { get; set; } = new();

    /// <summary>
    /// 是否绘制鼠标粒子效果（**老版本的开关，v0.26.0 起只用于配置迁移**，界面不再直接改它）。
    /// 新配置改用 <see cref="AutoEffects"/> / <see cref="ClickEffects"/> 两个 Id 列表：
    /// 老配置里没有这两个字段时按它迁移（开着 = 粒子拖尾 + 粒子爆炸，关着 = 两个都空），
    /// 保证老用户升级后的行为与以前一致。
    /// </summary>
    public bool ShowParticles { get; set; } = true;

    /// <summary>
    /// 自动效果 Id 列表（<c>null</c> = 老配置没有这个字段，加载时按 <see cref="ShowParticles"/> 迁移；
    /// 显式空数组 = 用户就是不要自动效果）。可选值见 <see cref="CursorEffects"/>：
    /// <c>particle-trail</c> 粒子拖尾、<c>cursor-glow</c> 鼠标散光。
    /// </summary>
    public List<string>? AutoEffects { get; set; }

    /// <summary>
    /// 点击效果 Id 列表（可多选；<c>null</c> = 老配置没有这个字段，按 <see cref="ShowParticles"/> 迁移）。
    /// 可选值见 <see cref="CursorEffects"/>：<c>particle-burst</c> 粒子爆炸、
    /// <c>dispersion</c> 散光扩散、<c>glow-flash</c> 光晕闪烁、<c>invert-circle</c> 反色圆环。
    /// 与自动效果互不影响：自动效果全关、点击效果照样能触发。
    /// </summary>
    public List<string>? ClickEffects { get; set; }

    // ---------- 光标特效可调参数（v0.37.0，主页设置里的滑块） ----------
    //
    // 默认值 = v0.36.x 的固定外观；老配置没有这些字段时读出来就是默认值、行为不变。
    // 取值范围 / 步进集中在 Core/Effects/CursorEffectTuning.cs：设置页按它生成滑块，
    // 渲染层（ParticleOverlay.Tuning）再按它夹取，避免两处各写一套数字。

    /// <summary>粒子拖尾：每基准帧生成数量（个/帧，默认 1）。</summary>
    public double TrailParticleCount { get; set; } = 1.0;

    /// <summary>粒子拖尾：粒子大小倍率（默认 1.0 = 原来的 5px）。</summary>
    public double TrailParticleSize { get; set; } = 1.0;

    /// <summary>鼠标散光：光晕半径 DIP（默认 46）。</summary>
    public double CursorGlowRadius { get; set; } = 46.0;

    /// <summary>粒子爆炸：一次炸开多少颗（默认 24；右键按同比例更多）。</summary>
    public double BurstParticleCount { get; set; } = 24.0;

    /// <summary>粒子爆炸：扩散范围倍率（默认 1.0 = 原来的速度 / 射程）。</summary>
    public double BurstRange { get; set; } = 1.0;

    /// <summary>散光扩散：外圈最大半径 DIP（默认 98）。</summary>
    public double DispersionRadius { get; set; } = 98.0;

    /// <summary>光晕闪烁：光团最大半径 DIP（默认 64）。</summary>
    public double GlowFlashRadius { get; set; } = 64.0;

    /// <summary>反色圆环：最大半径 DIP（默认 150，约等于 v0.36.x 的自动半径）。</summary>
    public double InvertCircleRadius { get; set; } = 150.0;

    /// <summary>
    /// 反色圆环：两个圆叠到同一片区域时，重叠处是否**再反一次变回正色**（奇偶叠加，v0.37.2，默认开）。
    /// 关掉 = 后触发的圆直接盖住先前的（重叠处仍是反色，和 v0.37.1 之前一样）。
    /// </summary>
    public bool InvertCircleOverlapCancels { get; set; } = true;

    /// <summary>
    /// 界面主题（「主页设置 → 界面风格」，默认 <see cref="UiTheme.Default"/>）。
    /// 除默认外还有液态玻璃 / 毛玻璃 / 亚克力 / 道系（墨金）四套。
    /// 旧配置文件没有这个字段时读出来就是默认值 —— 老用户升级后外观不变。
    /// </summary>
    public UiTheme UiTheme { get; set; } = UiTheme.Default;

    /// <summary>
    /// 外观模式（「主页设置 → 外观模式」，默认 <see cref="ThemeMode.Dark"/>）：
    /// 深色 / 浅色 / 跟随系统。JSON 键是 <c>themeMode</c>。
    /// 旧配置没有这个字段时按深色处理，升级后外观不变。
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("themeMode")]
    public ThemeMode AppearanceMode { get; set; } = ThemeMode.Dark;

    /// <summary>
    /// 默认风格的配色方案 Id（<c>default</c> / <c>teal</c> / <c>indigo</c> / … / <c>custom</c>）。
    /// 只对「默认」风格生效；玻璃三套和道系有自己的配色。旧配置没有时按 <c>default</c> 处理。
    /// </summary>
    public string PaletteId { get; set; } = ThemePalette.Default.Id;

    /// <summary>自定义配色的主色（<c>#RRGGBB</c>；只在 <see cref="PaletteId"/> = <c>custom</c> 时生效）。</summary>
    public string CustomAccentColor { get; set; } = "#4C8DFF";

    /// <summary>自定义配色的深色模式底色（<c>#RRGGBB</c>）。</summary>
    public string CustomDarkBackground { get; set; } = "#16181D";

    /// <summary>自定义配色的浅色模式底色（<c>#RRGGBB</c>）。</summary>
    public string CustomLightBackground { get; set; } = "#F5F7FB";

    /// <summary>
    /// 渲染 GPU 选择（v0.96.0，「主页设置 → 渲染与性能」，默认 <see cref="ShellRenderGpu.Auto"/>）。
    /// <para><b>null = 老配置没有这个字段</b>：首次启动时先看 Windows 图形首选项里本程序已有的设置
    /// （用户可能以前在 Windows 设置里手动指过独显），有就继承、没有就按「自动」，
    /// 之后落成明确值。这样升级不会把用户原来的显卡偏好冲掉。</para>
    /// <para>保存的值是 <c>"Auto"</c> / <c>"HighPerformance"</c> / <c>"PowerSaving"</c> / <c>"Software"</c>
    /// 字符串；改完需要重启本程序才生效（见 <c>GpuRenderPreference</c>）。</para>
    /// </summary>
    public ShellRenderGpu? RenderGpu { get; set; }

    /// <summary>
    /// 「云间天上」的云朵速度倍率（v0.91.0，默认 1.5）：1.0 = 原来的基准速度，范围 0 ~ 150；
    /// 只影响云朵横向漂移，不改其它主题。
    /// </summary>
    public double CloudSpeed { get; set; } = 1.5;

    /// <summary>
    /// 「云间天上」的云朵密度（v0.91.0，默认 8）：白天 / 夜晚每层显示几朵，范围 1 ~ 100；
    /// 云朵按窗口高度上下均匀分布，由渲染层动态生成。
    /// </summary>
    public int CloudDensity { get; set; } = 8;

    /// <summary>
    /// 窗口背景图文件名（「主页设置 → 界面风格 → 背景图」，v0.43.0）。
    /// 只存**文件名**（图片本体在 <c>Data\shell\background\</c>，见 <see cref="ShellBackgroundImage"/>），
    /// 配置跟着整个程序目录搬走也不会失效；<c>null</c> / 空 = 没设置背景图（旧配置读出来就是这样）。
    /// 只有半透明界面风格（液态玻璃 / 毛玻璃 / 亚克力）才会把它显示在面板后面。
    /// </summary>
    public string? BackgroundImage { get; set; }

    /// <summary>
    /// 用过的背景图文件名历史（v0.91.0，最新在前）：换图 / 清除时不再删旧文件，
    /// 设置页可以从历史里点回来。只存文件名，文件在 <c>Data\shell\background\</c>。
    /// </summary>
    public List<string> BackgroundImageHistory { get; set; } = new();

    /// <summary>是否使用应用内自绘光标（v0.91.0，默认 false = 用 Windows 系统光标）。</summary>
    public bool UseInAppCursor { get; set; }

    /// <summary>
    /// 应用内光标样式（v0.91.0）：<c>auto</c> = 跟随当前界面主题；<c>default</c> / <c>liquid</c> / <c>frosted</c> /
    /// <c>acrylic</c> / <c>dao</c> / <c>cloud</c> = 指定某一套；<c>custom</c> = 用上传的图片。
    /// </summary>
    public string CursorStyle { get; set; } = InAppCursorStyle.Auto;

    /// <summary>
    /// 应用内光标的深浅色系（v0.98.0）：<c>auto</c>（默认，跟着界面深 / 浅色走：浅色界面用深色系、深色界面用浅色系）/
    /// <c>light</c>（始终浅色系）/ <c>dark</c>（始终深色系）。和 <see cref="CursorStyle"/> 正交，只影响内置箭头的配色，
    /// 自定义图片不受影响。可选值见 <see cref="InAppCursorStyle.ToneDefinitions"/>。
    /// </summary>
    public string CursorTone { get; set; } = InAppCursorStyle.ToneAuto;

    /// <summary>自定义光标图片文件名（<c>Data\shell\cursor\</c>；<c>null</c> = 没上传）。</summary>
    public string? CustomCursorImage { get; set; }

    /// <summary>用过的自定义光标图片历史（最新在前，和背景图历史同一套逻辑）。</summary>
    public List<string> CursorImageHistory { get; set; } = new();

    /// <summary>
    /// 背景图铺法（v0.43.0）：<c>false</c>（默认）= 铺满窗口、保持比例、裁掉超出部分（UniformToFill）；
    /// <c>true</c> = 完整显示整张图、不裁剪（四周可能留边，Uniform）。两种都**不拉伸变形**。
    /// </summary>
    public bool BackgroundImageFitWhole { get; set; }

    /// <summary>
    /// 液态玻璃风格的背景图模糊度（v0.43.1，0~60 px，默认 0 = 清晰）。
    /// 主页设置里选中「液态玻璃」时，它下面会出现这条滑块；范围 / 默认值见 <see cref="ShellBackdropSettings"/>。
    /// </summary>
    public double LiquidGlassBlurRadius { get; set; } = ShellBackdropSettings.DefaultBlurRadius(UiTheme.LiquidGlass);

    /// <summary>毛玻璃风格的背景图模糊度（0~60 px，默认 28）。见 <see cref="LiquidGlassBlurRadius"/>。</summary>
    public double FrostedGlassBlurRadius { get; set; } = ShellBackdropSettings.DefaultBlurRadius(UiTheme.FrostedGlass);

    /// <summary>亚克力风格的背景图模糊度（0~60 px，默认 20）。见 <see cref="LiquidGlassBlurRadius"/>。</summary>
    public double AcrylicBlurRadius { get; set; } = ShellBackdropSettings.DefaultBlurRadius(UiTheme.Acrylic);

    /// <summary>
    /// 右键菜单的模糊材质（「主页设置 → 右键菜单」，默认 <see cref="ContextMenuBlurStyle.Auto"/>）：
    /// 只有半透明界面主题（液态玻璃 / 毛玻璃 / 亚克力）才真正生效；纯色 / 道系 / 云间天上会自动关闭。
    /// </summary>
    public ContextMenuBlurStyle ContextMenuBlur { get; set; } = ContextMenuBlurStyle.Auto;

    /// <summary>右键菜单模糊度（0~60 px，默认 18）。见 <see cref="ContextMenuAppearanceSettings.BlurRadiusRange"/>。</summary>
    public double ContextMenuBlurRadius { get; set; } = ContextMenuAppearanceSettings.DefaultBlurRadius;

    /// <summary>右键菜单出现效果（默认 / 滑出）。</summary>
    public ContextMenuAnimationStyle ContextMenuAnimation { get; set; } = ContextMenuAnimationStyle.Default;

    /// <summary>
    /// 主页「快速筛选」标签墙是否显示（「主页设置 → 主页显示」，默认 <c>true</c> = 和以前一样显示）。
    /// 标签多的时候整块墙比较占地方，不需要的人可以在设置里关掉；
    /// 关掉后搜索框仍然能按标签搜到功能。旧配置文件没有这个字段时按默认值 true 处理（行为不变）。
    /// </summary>
    public bool ShowHomeTags { get; set; } = true;

    /// <summary>
    /// 是否显示左侧「功能列表」栏（「主页设置 → 界面布局」，默认 <c>true</c> = 和以前一样显示，v0.66.0）。
    /// <para>关掉后整块侧边栏 + 分隔条一起收起、内容区占满宽度；想再打开在
    /// 主页设置里重新勾上（隐藏后仍可从面包屑「主页」回主页 → 设置）。
    /// 旧配置文件没有这个字段时读出来就是默认值 true，升级后界面不变。</para>
    /// </summary>
    public bool ShowSidebar { get; set; } = true;

    // ---------- 工具标签页（v1.50.0） ----------

    /// <summary>
    /// 是否启用工具标签页（「主页设置 → 界面布局 → 工具标签页」，默认 <c>true</c>）。
    /// <para>开启后，工具 / 分类页可以放在多个标签里；关闭后回到单页模式。
    /// 标签栏本身是外壳级的，改一下立即生效，不需要重启。</para>
    /// </summary>
    public bool ToolTabsEnabled { get; set; } = true;

    /// <summary>
    /// 标签栏摆放位置（默认 <see cref="ToolTabPlacement.Top"/> 上方；可选左侧竖栏）。
    /// 只有 <see cref="ToolTabsEnabled"/> = true 时生效。
    /// </summary>
    public ToolTabPlacement TabPlacement { get; set; } = ToolTabPlacement.Top;

    /// <summary>
    /// 是否在顶部显示面包屑（主页 › 类别 › 工具）。
    /// <para>默认 <c>false</c>：有标签页之后面包屑比较占地方，默认收起；
    /// 需要时可在「主页设置 → 界面布局」打开。老配置没有这个字段时也按关闭处理。</para>
    /// </summary>
    public bool ShowBreadcrumb { get; set; }

    /// <summary>
    /// 左侧是否启用「快捷功能栏」（「主页设置 → 界面布局」，默认 <c>false</c> = 原来的全功能列表）。
    /// <para>启用后侧边栏只显示「首页 + 用户自己放进来的工具」，顺序也由用户决定：
    /// 从主页把功能卡片拖到侧栏即可添加，侧栏条目右侧的 ⋮ 上下拖动调整顺序、✕ 移除。
    /// 关掉后立刻回到完整的功能列表（快捷栏内容保留，下次再开还是这些）。
    /// 旧配置文件没有这个字段时读出来就是 <c>false</c>，升级后界面不变。</para>
    /// </summary>
    public bool QuickSidebarEnabled { get; set; }

    /// <summary>
    /// 快捷功能栏里的工具 Id（按**显示顺序**存放；默认空列表）。
    /// <para>只存 Id 不存工具实例：插件 / 工具被删掉后旧 Id 会被忽略（启动时自动清理）。
    /// 从主页拖卡片到侧栏、拖动排序、点 ✕ 移除都会改这个列表，后台内容比对会自动落盘。</para>
    /// </summary>
    public List<string> QuickSidebarTools { get; set; } = new();

    // ---------- 粒子颜色（v0.22.0，主页设置「粒子颜色」卡片） ----------

    /// <summary>是否启用自定义粒子颜色（默认关 = 原来的淡紫白，行为完全不变）。</summary>
    public bool ParticleCustomColors { get; set; }

    /// <summary>颜色 1 是否启用（默认开，但总开关关着时不生效）。</summary>
    public bool ParticleColor1Enabled { get; set; } = true;

    /// <summary>颜色 2 是否启用；只启用其中一种时粒子是单色，两种都启用时在区间内随机取色。</summary>
    public bool ParticleColor2Enabled { get; set; } = true;

    /// <summary>颜色 1（<c>#RRGGBB</c>）。</summary>
    public string ParticleColor1 { get; set; } = "#F2EEFF";

    /// <summary>颜色 2（<c>#RRGGBB</c>）。</summary>
    public string ParticleColor2 { get; set; } = "#8FB4FF";

    /// <summary>
    /// 是否把本工具登记进 Windows 右键「打开方式」（主页设置 → 打开方式关联，v0.79.0，默认 <c>false</c>）。
    /// <para>只有 <b>Release 构建 / publish.ps1 发布版</b>才能打开；Debug 构建固定在关闭状态（界面灰掉），
    /// 启动时还会自动清理残留，避免把 <c>bin\Debug</c> 路径写进系统注册表。</para>
    /// <para>关着时每次启动都会自动清掉「打开方式」里本工具的残留（Windows 会记住旧登记）；
    /// 打开时启动会按当前 exe 路径刷新入口副本。开关状态会随本配置自动落盘。</para>
    /// </summary>
    public bool OpenWithAssociationEnabled { get; set; }

    /// <summary>
    /// 点窗口右上角 × 时的行为（主页设置里的选项，默认 <see cref="ShellCloseAction.Exit"/> = 关闭应用）。
    /// 选 <see cref="ShellCloseAction.MinimizeToTray"/> 后 × 只把窗口藏到托盘，应用继续在后台运行。
    /// </summary>
    public ShellCloseAction CloseAction { get; set; } = ShellCloseAction.Exit;

    /// <summary>
    /// 开机自启（主页设置 → 开机自启，v0.99.0，默认 <c>false</c> = 关）。
    /// <para>打开 = 往当前用户注册表 <c>HKCU\…\CurrentVersion\Run</c> 写一条指向本程序 exe 的启动项
    /// （见 <see cref="YuLiangToolkit.Core.Shell.StartupRegistration"/>）；关闭 = 清掉这条启动项。
    /// 只写 HKCU，不需要管理员权限。</para>
    /// <para>这里存的是**用户的意愿**，系统里的实际登记以注册表为准：启动 / 重建配置 / 导入配置后会按它
    /// 把两边对齐（开着就刷新成当前 exe 路径，关着就清残留 —— 程序换目录后开机启动不会指向旧位置）。</para>
    /// </summary>
    public bool StartWithWindows { get; set; }

    /// <summary>
    /// 工具页可拖拽分隔条「鼠标不在上面时」的提示线透明度（0~1，默认 0.18）。
    /// 0 = 平时完全看不见（只能靠光标变成 ↔ / ↕ 发现缝隙）；1 = 一直显示一条实心蓝线。
    /// 主页设置 → 界面布局里的滑块调整，改一下所有工具页立即生效（外壳写
    /// <see cref="YuLiangToolkit.Core.Mvvm.PaneSplitterSettings"/>，工具页的分隔条监听它）。
    /// </summary>
    public double PaneSplitterHintOpacity { get; set; } = PaneSplitterSettings.DefaultRestOpacity;

    /// <summary>取某个功能上次使用时间（没有记录返回 null）。</summary>
    public DateTime? GetLastUsed(string toolId)
        => LastUsed.TryGetValue(toolId, out var time) ? time : null;

    /// <summary>记录某个功能刚刚被使用（字典改动会被后台自动保存捡到）。</summary>
    public void MarkUsed(string toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return;
        LastUsed[toolId] = DateTime.Now;
    }
}
