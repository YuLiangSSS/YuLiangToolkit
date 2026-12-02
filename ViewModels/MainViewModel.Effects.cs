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
    // ---------- 光标特效（自动效果 / 点击效果，v0.26.0） ----------
    //
    // 两套特效完全独立、各自可多选（清单见 Core/Effects/CursorEffects.cs）：
    //   自动效果：particle-trail 粒子拖尾 / cursor-glow 鼠标散光；
    //   点击效果：particle-burst 粒子爆炸 / dispersion 散光扩散 / glow-flash 光晕闪烁 / invert-circle 反色圆环。
    // 勾选状态存进 Config\shell\config.json 的 autoEffects / clickEffects（字符串数组）。
    // 设置页按清单自动渲染，以后加新特效不用改设置页 XAML。

    /// <summary>自动效果 Id 列表（逗号分隔，绑给 <c>ParticleOverlay.AutoEffects</c>）。</summary>
    public string AutoEffectIds => CursorEffects.Join(SelectedEffectIds(AutoEffectOptions));

    /// <summary>点击效果 Id 列表（逗号分隔，绑给 <c>ParticleOverlay.ClickEffects</c>）。</summary>
    public string ClickEffectIds => CursorEffects.Join(SelectedEffectIds(ClickEffectOptions));

    /// <summary>
    /// 当前勾选里有没有「粒子类」效果（拖尾 / 爆炸）—— 设置页用它决定「粒子颜色」卡是否可用：
    /// 只开散光 / 闪光时，粒子颜色没有意义，置灰即可。
    /// </summary>
    public bool HasParticleEffectSelected
        => IsEffectSelected(AutoEffectOptions, CursorEffects.ParticleTrail)
           || IsEffectSelected(ClickEffectOptions, CursorEffects.ParticleBurst);

    /// <summary>构建特效勾选项 + 迁移老配置（老版本只有 <c>showParticles</c> 布尔开关）。</summary>
    private void InitializeEffects()
    {
        // 老配置没有 autoEffects / clickEffects 字段时：沿用老的 showParticles 语义
        // （开 = 粒子拖尾 + 粒子爆炸；关 = 两个都空），保证升级后行为不变。
        var fallbackAuto = _shell.ShowParticles
            ? CursorEffects.DefaultSelection(CursorEffectTrigger.Auto)
            : Array.Empty<string>();
        var fallbackClick = _shell.ShowParticles
            ? CursorEffects.DefaultSelection(CursorEffectTrigger.Click)
            : Array.Empty<string>();

        var auto = CursorEffects.Normalize(_shell.AutoEffects, CursorEffectTrigger.Auto, fallbackAuto);
        var click = CursorEffects.Normalize(_shell.ClickEffects, CursorEffectTrigger.Click, fallbackClick);

        // 立刻写回配置：老配置文件在这一步补上两个数组字段（之后不再靠 showParticles 迁移）。
        _shell.AutoEffects = auto.ToList();
        _shell.ClickEffects = click.ToList();

        // 每个特效的参数滑块直接挂到它自己的 ShellEffectOption 上：设置页把滑块嵌在勾选框下面，
        // 只有勾选了该特效才显示（v0.37.3 起不再把所有参数堆在卡片底部）。
        var autoSliders = BuildAutoEffectSliders();
        var clickSliders = BuildClickEffectSliders();

        AutoEffectOptions = BuildEffectOptions(CursorEffectTrigger.Auto, auto, autoSliders);
        ClickEffectOptions = BuildEffectOptions(CursorEffectTrigger.Click, click, clickSliders);
    }

    /// <summary>
    /// 当前特效参数（绑给 <c>ParticleOverlay.Tuning</c>）：任何滑块一改就通知，渲染层立即生效。
    /// 值从配置读，越界 / 手改坏的值由 <see cref="CursorEffectTuning.Normalized"/> 兜住。
    /// </summary>
    public CursorEffectTuning EffectTuning => new CursorEffectTuning(
        _shell.TrailParticleCount,
        _shell.TrailParticleSize,
        _shell.CursorGlowRadius,
        _shell.BurstParticleCount,
        _shell.BurstRange,
        _shell.DispersionRadius,
        _shell.GlowFlashRadius,
        _shell.InvertCircleRadius,
        _shell.InvertCircleOverlapCancels).Normalized();

    /// <summary>
    /// 反色圆环：两个圆重叠时，重叠处是否**再反一次变回正色**（主页设置「反色圆环」参数下面的复选框）。
    /// 写配置并通知渲染层（<see cref="EffectTuning"/>）立即生效；关掉 = 后触发的圆直接盖住先前的。
    /// </summary>
    public bool InvertCircleOverlapCancels
    {
        get => _shell.InvertCircleOverlapCancels;
        set
        {
            if (_shell.InvertCircleOverlapCancels == value) return;
            _shell.InvertCircleOverlapCancels = value;
            OnPropertyChanged();
            NotifyTuningChanged();
        }
    }

    /// <summary>构造一条滑块：值变 → 写配置 + 通知 <see cref="EffectTuning"/> 让渲染层跟着改。</summary>
    private ShellSliderOption Slider(
        string id,
        string effectId,
        string label,
        string description,
        CursorEffectRange range,
        double value,
        string unit,
        Action<double> write)
        => new(id, effectId, label, description, range, value, unit, write);

    /// <summary>自动效果参数：粒子拖尾（数量 / 大小）+ 鼠标散光（半径）。</summary>
    private IReadOnlyList<ShellSliderOption> BuildAutoEffectSliders() => new List<ShellSliderOption>
    {
        Slider("trail-count", CursorEffects.ParticleTrail, "粒子拖尾 · 数量",
            "鼠标移动时每帧冒出的粒子数（个/帧）；调大更密，0.5 一档。",
            CursorEffectTuning.TrailCountRange, _shell.TrailParticleCount, " 个/帧",
            value => { _shell.TrailParticleCount = value; NotifyTuningChanged(); }),
        Slider("trail-size", CursorEffects.ParticleTrail, "粒子拖尾 · 大小",
            "粒子初始直径的倍率（1.0 = 原来的 5px 左右）。",
            CursorEffectTuning.TrailSizeRange, _shell.TrailParticleSize, " ×",
            value => { _shell.TrailParticleSize = value; NotifyTuningChanged(); }),
        Slider("glow-radius", CursorEffects.CursorGlow, "鼠标散光 · 半径",
            "鼠标位置那圈发散光的半径（DIP），调大更明显。",
            CursorEffectTuning.GlowRadiusRange, _shell.CursorGlowRadius, " DIP",
            value => { _shell.CursorGlowRadius = value; NotifyTuningChanged(); }),
    };

    /// <summary>点击效果参数：爆炸（数量 / 范围）、散光扩散半径、光晕闪烁半径、反色圆环半径。</summary>
    private IReadOnlyList<ShellSliderOption> BuildClickEffectSliders() => new List<ShellSliderOption>
    {
        Slider("burst-count", CursorEffects.ParticleBurst, "粒子爆炸 · 数量",
            "一次点击炸开多少颗（颗）；右键按同样比例更多。",
            CursorEffectTuning.BurstCountRange, _shell.BurstParticleCount, " 颗",
            value => { _shell.BurstParticleCount = value; NotifyTuningChanged(); }),
        Slider("burst-range", CursorEffects.ParticleBurst, "粒子爆炸 · 范围",
            "爆炸粒子飞出的距离倍率（1.0 = 原来的射程）。",
            CursorEffectTuning.BurstRangeRange, _shell.BurstRange, " ×",
            value => { _shell.BurstRange = value; NotifyTuningChanged(); }),
        Slider("dispersion-radius", CursorEffects.Dispersion, "散光扩散 · 半径",
            "点击处色散光环扩散到的最大半径（DIP）。",
            CursorEffectTuning.DispersionRadiusRange, _shell.DispersionRadius, " DIP",
            value => { _shell.DispersionRadius = value; NotifyTuningChanged(); }),
        Slider("flash-radius", CursorEffects.GlowFlash, "光晕闪烁 · 半径",
            "点击处那团柔光闪到多大（DIP）。",
            CursorEffectTuning.GlowFlashRadiusRange, _shell.GlowFlashRadius, " DIP",
            value => { _shell.GlowFlashRadius = value; NotifyTuningChanged(); }),
        Slider("invert-radius", CursorEffects.InvertCircle, "反色圆环 · 半径",
            "反色圆形区域的最大半径（DIP，直径 = 2 倍）；默认 150。",
            CursorEffectTuning.InvertRadiusRange, _shell.InvertCircleRadius, " DIP",
            value => { _shell.InvertCircleRadius = value; NotifyTuningChanged(); }),
    };

    /// <summary>滑块改动后通知渲染层（<c>ParticleOverlay.Tuning</c> 绑定的是这个属性）。</summary>
    private void NotifyTuningChanged() => OnPropertyChanged(nameof(EffectTuning));

    /// <summary>按清单建特效勾选项，并把属于它的参数滑块一起挂上（设置页嵌在勾选框下面显示）。</summary>
    private IReadOnlyList<ShellEffectOption> BuildEffectOptions(
        CursorEffectTrigger trigger,
        IReadOnlyList<string> selected,
        IReadOnlyList<ShellSliderOption> sliders)
        => CursorEffects.For(trigger)
            .Select(definition => new ShellEffectOption(
                definition,
                selected.Contains(definition.Id, StringComparer.OrdinalIgnoreCase),
                OnEffectSelectionChanged,
                sliders.Where(slider =>
                        string.Equals(slider.EffectId, definition.Id, StringComparison.OrdinalIgnoreCase))
                    .ToList()))
            .ToList();

    /// <summary>任一特效勾选变化：写配置（自动落盘）+ 通知渲染层与「粒子颜色」可用性。</summary>
    private void OnEffectSelectionChanged()
    {
        _shell.AutoEffects = SelectedEffectIds(AutoEffectOptions).ToList();
        _shell.ClickEffects = SelectedEffectIds(ClickEffectOptions).ToList();

        OnPropertyChanged(nameof(AutoEffectIds));
        OnPropertyChanged(nameof(ClickEffectIds));
        OnPropertyChanged(nameof(HasParticleEffectSelected));
    }

    private static IReadOnlyList<string> SelectedEffectIds(IReadOnlyList<ShellEffectOption> options)
        => CursorEffects.For(options.Count > 0 ? options[0].Definition.Trigger : CursorEffectTrigger.Auto)
            .Where(definition => IsEffectSelected(options, definition.Id))
            .Select(definition => definition.Id)
            .ToList();

    private static bool IsEffectSelected(IReadOnlyList<ShellEffectOption> options, string id)
        => options.Any(option => option.IsSelected
                                 && string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase));
}
