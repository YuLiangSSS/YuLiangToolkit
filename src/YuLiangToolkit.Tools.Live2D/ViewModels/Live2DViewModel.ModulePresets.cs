using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Tools.Live2D.Ai;
using YuLiangToolkit.Tools.Live2D.Audio;
using YuLiangToolkit.Tools.Live2D.Speech;
using YuLiangToolkit.Tools.Live2D.Interop;
using YuLiangToolkit.Tools.Live2D.Mocap;
using YuLiangToolkit.Tools.Live2D.Model;
using YuLiangToolkit.Tools.Live2D.Play;
using YuLiangToolkit.Tools.Live2D.Rendering;
using YuLiangToolkit.Tools.Live2D.Views;

namespace YuLiangToolkit.Tools.Live2D.ViewModels;

public sealed partial class Live2DViewModel
{
    // ---------- 锁定 / 预设（面部 / 身体 / 手臂三张卡共用一套机制） ----------

    /// <summary>锁定「面部测试 · 头部转动」组（左右转 / 上下 / 歪头）：每帧强制回填。
    /// 注意：锁了这组，摇一摇 / 前后摇的点头就动不了头 —— 想让身体晃动带着头就别锁这组。</summary>
    public bool FaceHeadOverrideEnabled
    {
        get => Cfg.FaceHeadOverrideEnabled;
        set
        {
            if (Cfg.FaceHeadOverrideEnabled == value) return;
            Cfg.FaceHeadOverrideEnabled = value;
            OnPropertyChanged();
            ApplyFaceGroupLock("faceHead", value);
        }
    }

    /// <summary>锁定「面部测试 · 眼睛」组：每帧强制回填（眨眼 / 眼控 / 表情都盖不动）。</summary>
    public bool FaceEyeOverrideEnabled
    {
        get => Cfg.FaceEyeOverrideEnabled;
        set
        {
            if (Cfg.FaceEyeOverrideEnabled == value) return;
            Cfg.FaceEyeOverrideEnabled = value;
            OnPropertyChanged();
            ApplyFaceGroupLock("faceEye", value);
        }
    }

    /// <summary>锁定「面部测试 · 嘴」组：每帧强制回填（跟唱 / 动捕张嘴 / 说话口型都盖不动）。</summary>
    public bool FaceMouthOverrideEnabled
    {
        get => Cfg.FaceMouthOverrideEnabled;
        set
        {
            if (Cfg.FaceMouthOverrideEnabled == value) return;
            Cfg.FaceMouthOverrideEnabled = value;
            OnPropertyChanged();
            ApplyFaceGroupLock("faceMouth", value);
        }
    }

    /// <summary>锁定「面部测试 · 舌头」组：每帧强制回填。</summary>
    public bool FaceTongueOverrideEnabled
    {
        get => Cfg.FaceTongueOverrideEnabled;
        set
        {
            if (Cfg.FaceTongueOverrideEnabled == value) return;
            Cfg.FaceTongueOverrideEnabled = value;
            OnPropertyChanged();
            ApplyFaceGroupLock("faceTongue", value);
        }
    }

    /// <summary>
    /// 面部分组锁定开关变化：开 = 把这一组当前值钉进固定参数层（每帧回填，盖过待机 / 眨眼 /
    /// 动作 / 表情 / 晃动 / 互动）；关 = 解除这一组，参数交还给各驱动系统。
    /// 头部组（faceHead）开锁时会把「拖动头部滑杆自动钉住」的那层（head）合并掉 —— 锁定层统一管理；
    /// 解锁时两层都放开（重新拖滑杆会再次钉住）。
    /// </summary>
    private void ApplyFaceGroupLock(string runtimeGroup, bool enabled)
    {
        var runtime = Runtime;
        if (!enabled)
        {
            runtime?.ClearParameterOverrides(runtimeGroup);
            if (runtimeGroup == "faceHead") runtime?.ClearParameterOverrides("head");
        }
        else if (runtime is not null)
        {
            foreach (var row in RowsFor(runtimeGroup))
            {
                runtime.SetParameterOverride(runtimeGroup, row.Id, (float)row.Value);
            }

            if (runtimeGroup == "faceHead") runtime.ClearParameterOverrides("head");
        }

        var displayName = runtimeGroup switch
        {
            "faceHead" => "头部转动",
            "faceEye" => "眼睛",
            "faceMouth" => "嘴",
            _ => "舌头",
        };
        var message = enabled
            ? $"面部测试：已锁定{displayName}组（每帧固定；注意锁头部组会让摇一摇 / 前后摇的点头动不了头）"
            : $"面部测试：已解除{displayName}组锁定（参数交还给动作 / 待机 / 晃动系统）";
        Log(message);
        StatusText = message;
    }

    /// <summary>锁定「身体测试」手动身体参数：每帧强制回填固定姿势，晃动 / 动作 / 物理复位都改不动。</summary>
    public bool BodyOverrideEnabled
    {
        get => Cfg.BodyOverrideEnabled;
        set
        {
            if (Cfg.BodyOverrideEnabled == value) return;
            Cfg.BodyOverrideEnabled = value;
            OnPropertyChanged();
            ApplyModuleOverrideState("body", value);
            Log(value ? "身体测试：已锁定当前姿势（晃动 / 动作 / 物理都改不动了；锁定的身体角度照常带动物理）"
                      : "身体测试：已解除锁定（姿势交还给晃动 / 动作系统）");
        }
    }

    /// <summary>锁定「手臂 &amp; 姿势」卡调好的手臂 / 肩膀参数：每帧强制回填，动作 / 手势都盖不动。</summary>
    public bool ArmOverrideEnabled
    {
        get => Cfg.ArmOverrideEnabled;
        set
        {
            if (Cfg.ArmOverrideEnabled == value) return;
            Cfg.ArmOverrideEnabled = value;
            OnPropertyChanged();
            ApplyModuleOverrideState("arms", value);
            Log(value ? "手臂：已锁定当前手臂 / 肩膀参数（动作 / 手势都改不动了）"
                      : "手臂：已解除锁定（参数交还给动作系统）");
        }
    }

    /// <summary>
    /// 给调试钩子 / 验收用：把面部测试卡里每个参数的实际值拼成多行文本
    /// （含范围与默认值，方便判断哪些手动值被运行时每帧覆盖了）。
    /// </summary>
    public string BuildFaceValuesSnapshot()
    {
        var builder = new System.Text.StringBuilder();
        void AddGroup(string title, ObservableCollection<FaceParameterRowViewModel> rows)
        {
            builder.AppendLine("[" + title + "]");
            foreach (var row in rows)
            {
                builder.AppendLine($"  {row.Id} = {row.Value:0.000}（范围 {row.Minimum:0.###}~{row.Maximum:0.###}，" +
                                   $"默认 {row.DefaultValue:0.###}）");
            }
        }

        AddGroup("眼睛", FaceEyeParameters);
        AddGroup("嘴", FaceMouthParameters);
        AddGroup("舌头", FaceTongueParameters);
        return builder.ToString();
    }

    // ===================== 音乐跟唱 · 律动 =====================

    /// <summary>识别模式选项（配置里存中文名字符串，运行时映射到 MusicVocalMode）。</summary>
    public IReadOnlyList<OptionItem<string>> MusicModeOptions { get; } = OptionItem.From(
        ("自动识别", "自动识别（推荐）"),
        ("强制跟唱", "强制跟唱（跟唱 + 摇晃）"),
        ("强制纯音乐", "强制纯音乐（只摇晃）"));

    /// <summary>当前识别模式。</summary>
    public OptionItem<string>? SelectedMusicMode
    {
        get => _selectedMusicMode;
        set
        {
            if (!Set(ref _selectedMusicMode, value) || value is null) return;
            Cfg.MusicReactiveMode = value.Value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();   // 模式只影响运行时属性，不用重启采集
            Log("音乐跟唱模式：" + value.Label);
        }
    }

    /// <summary>启用音乐跟唱 / 律动（Windows 回环采集系统正在播放的声音，不申请麦克风、不录音、不保存）。</summary>
    public bool MusicReactiveEnabled
    {
        get => Cfg.MusicReactiveEnabled;
        set
        {
            if (Cfg.MusicReactiveEnabled == value) return;
            Cfg.MusicReactiveEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
            Session.ApplyMusicSettings();   // 开关 → 启停 / 释放音频回环采集
            StatusText = value ? "正在启动音乐跟唱（采集系统正在播放的声音）…" : "已关闭音乐跟唱";
            Log(value ? "音乐跟唱：已开启（WASAPI 回环采集系统声音，不使用麦克风）" : "音乐跟唱：已关闭，音频采集已释放");
        }
    }

    /// <summary>识别灵敏度（0.3 ~ 3；越大越容易判成「带歌词」）。</summary>
    public double MusicReactiveSensitivity
    {
        get => Math.Clamp(Cfg.MusicReactiveSensitivity, 0.3, 3);
        set
        {
            var clamped = Math.Clamp(value, 0.3, 3);
            if (Math.Abs(Cfg.MusicReactiveSensitivity - clamped) < 0.001) return;
            Cfg.MusicReactiveSensitivity = clamped;
            OnPropertyChanged();
            Session.ApplyMusicSettings();   // 灵敏度直接转给分析器，不重启采集
        }
    }

    /// <summary>跟唱嘴型幅度倍率（0 ~ 1.5）。</summary>
    public double MusicLipSyncStrength
    {
        get => Math.Clamp(Cfg.MusicLipSyncStrength, 0, 1.5);
        set
        {
            var clamped = Math.Clamp(value, 0, 1.5);
            if (Math.Abs(Cfg.MusicLipSyncStrength - clamped) < 0.001) return;
            Cfg.MusicLipSyncStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>身体摇晃幅度倍率（0 ~ 1.5）。</summary>
    public double MusicSwayStrength
    {
        get => Math.Clamp(Cfg.MusicSwayStrength, 0, 1.5);
        set
        {
            var clamped = Math.Clamp(value, 0, 1.5);
            if (Math.Abs(Cfg.MusicSwayStrength - clamped) < 0.001) return;
            Cfg.MusicSwayStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>是否跟随节拍摇晃身体。</summary>
    public bool MusicSwayEnabled
    {
        get => Cfg.MusicSwayEnabled;
        set
        {
            if (Cfg.MusicSwayEnabled == value) return;
            Cfg.MusicSwayEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>是否轻微点头（跟着节拍轻点）。</summary>
    public bool MusicHeadBobEnabled
    {
        get => Cfg.MusicHeadBobEnabled;
        set
        {
            if (Cfg.MusicHeadBobEnabled == value) return;
            Cfg.MusicHeadBobEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>音乐卡状态行（未启用 / 启动中 / 静音 / 识别中 / 纯音乐 / 带歌词 + 置信度）。</summary>
    public string MusicStatusText
    {
        get => _musicStatusText;
        private set => Set(ref _musicStatusText, value);
    }

    /// <summary>置信度文本。</summary>
    public string MusicConfidenceText
    {
        get => _musicConfidenceText;
        private set => Set(ref _musicConfidenceText, value);
    }

    /// <summary>媒体信息行（歌名 - 歌手 · 播放器；拿不到显示 —）。</summary>
    public string MusicMediaText
    {
        get => _musicMediaText;
        private set => Set(ref _musicMediaText, value);
    }

    /// <summary>音频采集错误（空 = 没错误）。</summary>
    public string MusicErrorText
    {
        get => _musicErrorText;
        private set
        {
            if (!Set(ref _musicErrorText, value)) return;
            OnPropertyChanged(nameof(HasMusicError));
        }
    }

    /// <summary>是否有音频采集错误。</summary>
    public bool HasMusicError => !string.IsNullOrWhiteSpace(MusicErrorText);

    /// <summary>实时音高文本（YIN 基频；无效显示 —）。</summary>
    public string MusicPitchText
    {
        get => _musicPitchText;
        private set => Set(ref _musicPitchText, value);
    }

    /// <summary>实时 BPM 文本（0 = 还没估出来）。</summary>
    public string MusicBpmText
    {
        get => _musicBpmText;
        private set => Set(ref _musicBpmText, value);
    }

    /// <summary>实时「身体倾斜 +0.62°」文本（以脚为支点的整身轻倾，100ms 刷新）。</summary>
    public string MusicBodyLeanText
    {
        get => _musicBodyLeanText;
        private set => Set(ref _musicBodyLeanText, value);
    }

    /// <summary>
    /// 截图 / 验收用：把预览与桌宠的倾斜角临时钉住（只影响 UI 渲染层，不改运行时数值、不写配置）。
    /// null = 跟随 <c>runtime.BodyLeanDegrees</c>。
    /// </summary>
    public double? LeanOverrideDegrees
    {
        get => _leanOverrideDegrees;
        set
        {
            if (!Set(ref _leanOverrideDegrees, value)) return;
            Log(value is { } degrees
                ? $"截图模式：预览/桌宠倾斜角临时固定为 {degrees:+0.00;-0.00;0.00}°（仅 UI 演示）"
                : "预览/桌宠倾斜角恢复跟随运行时 BodyLeanDegrees");
        }
    }

    /// <summary>实时 RMS（0~1，进度条用）。</summary>
    public double MusicRms
    {
        get => _musicRms;
        private set => Set(ref _musicRms, value);
    }

    /// <summary>实时人声分数（0~1，进度条用）。</summary>
    public double MusicVocalScore
    {
        get => _musicVocalScore;
        private set => Set(ref _musicVocalScore, value);
    }

    /// <summary>实时置信度（0~1，进度条用）。</summary>
    public double MusicConfidence
    {
        get => _musicConfidence;
        private set => Set(ref _musicConfidence, value);
    }

    /// <summary>实时节拍强度（0~1，进度条用）。</summary>
    public double MusicBeatStrength
    {
        get => _musicBeatStrength;
        private set => Set(ref _musicBeatStrength, value);
    }

    /// <summary>实时中心声道占比（0~1，进度条用）。</summary>
    public double MusicCenterRatio
    {
        get => _musicCenterRatio;
        private set => Set(ref _musicCenterRatio, value);
    }

    /// <summary>实时音节调制（0~1，进度条用）。</summary>
    public double MusicSyllabic
    {
        get => _musicSyllabic;
        private set => Set(ref _musicSyllabic, value);
    }

}
