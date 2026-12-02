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
    /// <summary>
    /// 页面 100ms 定时器调用：刷新音乐卡的状态 / 媒体信息 / 实时数据。
    /// 数据来自会话持有的音频回环数据源（<c>MusicReactiveSource.Latest</c>），只读快照。
    /// </summary>
    public void UpdateMusicPanel(
        bool enabled,
        bool running,
        string? error,
        string mediaText,
        MusicContentKind kind,
        double confidence,
        double rms,
        double vocalScore,
        double beatStrength,
        double centerVoiceRatio,
        double syllabicModulation,
        bool pitchValid,
        double pitchHz,
        double bpm,
        double bodyLeanDegrees)
    {
        if (!string.Equals(MusicMediaText, mediaText, StringComparison.Ordinal)) MusicMediaText = mediaText;

        var errorText = error ?? "";
        if (!string.Equals(MusicErrorText, errorText, StringComparison.Ordinal)) MusicErrorText = errorText;

        var leanText = $"身体倾斜 {bodyLeanDegrees:+0.00;-0.00;0.00}°";
        if (!string.Equals(MusicBodyLeanText, leanText, StringComparison.Ordinal)) MusicBodyLeanText = leanText;

        // 实时数值（进度条 0~1，文本两位小数）
        MusicRms = Math.Clamp(rms, 0, 1);
        MusicVocalScore = Math.Clamp(vocalScore, 0, 1);
        MusicConfidence = Math.Clamp(confidence, 0, 1);
        MusicBeatStrength = Math.Clamp(beatStrength, 0, 1);
        MusicCenterRatio = Math.Clamp(centerVoiceRatio, 0, 1);
        MusicSyllabic = Math.Clamp(syllabicModulation, 0, 1);
        MusicPitchText = pitchValid && pitchHz > 0 ? $"{pitchHz:0.0} Hz" : "—";
        MusicBpmText = bpm > 0 ? $"{bpm:0.0}" : "—";

        MusicConfidenceText = confidence > 0.001 ? $"置信度 {confidence:0.00}" : "置信度 —";

        if (!enabled)
        {
            MusicStatusText = "未启用（打开开关后会采集系统正在播放的声音）";
            return;
        }

        if (!running)
        {
            MusicStatusText = HasMusicError
                ? "音频采集未运行：" + MusicErrorText
                : "正在启动音频回环采集…";
            return;
        }

        var kindText = kind switch
        {
            MusicContentKind.Silent => "静音 / 没在放声音（采集正常）",
            MusicContentKind.Instrumental => "纯音乐（只摇晃，不跟唱）",
            MusicContentKind.VocalSong => "带歌词（跟唱 + 摇晃）",
            _ => "识别中…",
        };
        MusicStatusText = kindText + (confidence > 0.001 ? $"，{MusicConfidenceText}" : "");
    }

    // ===================== 🖐 手臂 & 姿势（动作演示） =====================

    private static readonly string[] LeftArmIds = { "LArm", "LForearm", "LWrist", "LHand", "Param39" };
    private static readonly string[] RightArmIds = { "RArm", "RForearm", "RWrist", "RHand", "Param59" };
    private static readonly string[] ShoulderIds = { "ShoulderX", "ShoulderY", "ShoulderZ" };

    /// <summary>左臂参数行（大臂 / 小臂 / 手腕 / 手 + 大臂透视）。</summary>
    public ObservableCollection<ArmParameterRowViewModel> LeftArmParameters { get; } = new();

    /// <summary>右臂参数行。</summary>
    public ObservableCollection<ArmParameterRowViewModel> RightArmParameters { get; } = new();

    /// <summary>肩膀参数行（X / Y / Z）。</summary>
    public ObservableCollection<ArmParameterRowViewModel> ShoulderParameters { get; } = new();

    /// <summary>手势按钮（作者原生手势；运行时 <c>PlayGesture(id)</c>）。
    /// 参数姿势（举手打招呼 / 比心 / 叉腰 / 抱头等）已删——手臂参数画面上看不出变化。</summary>
    public IReadOnlyList<ActionChipViewModel> GestureActions { get; } = new[]
    {
        new ActionChipViewModel("抱胸致意", "抱胸致意"),
        new ActionChipViewModel("竖起食指", "竖起食指"),
        new ActionChipViewModel("拿起狗尾草", "拿起狗尾草"),
    };

    /// <summary>表演按钮（运行时 <c>PlayPerformance(id)</c>；全身编排：身体 / 腰 / 头 / 眼嘴 + 表情装饰联动）。</summary>
    public IReadOnlyList<ActionChipViewModel> Performances { get; } = new[]
    {
        new ActionChipViewModel("元气早安", "元气早安"),
        new ActionChipViewModel("开心蹦跳", "开心蹦跳"),
        new ActionChipViewModel("好奇打量", "好奇打量"),
        new ActionChipViewModel("傲娇别扭", "傲娇别扭"),
        new ActionChipViewModel("害羞心动", "害羞心动"),
        new ActionChipViewModel("委屈抽泣", "委屈抽泣"),
        new ActionChipViewModel("唱跳小曲", "唱跳小曲"),
        new ActionChipViewModel("眼镜变装", "眼镜变装"),
        new ActionChipViewModel("钢盆敲敲", "钢盆敲敲"),
        new ActionChipViewModel("变身小兔", "变身小兔"),
    };

    /// <summary>舞蹈模式选项（大幅身体编排）。</summary>
    public IReadOnlyList<OptionItem<string>> DanceModeOptions { get; } = OptionItem.From(
        ("左右摇摆", "左右摇摆"),
        ("转身律动", "转身律动"),
        ("蹦跳律动", "蹦跳律动"),
        ("扭腰摆胯", "扭腰摆胯"));

    /// <summary>当前选中的舞蹈模式。</summary>
    public OptionItem<string>? SelectedDanceMode
    {
        get => _selectedDanceMode;
        set
        {
            if (!Set(ref _selectedDanceMode, value) || value is null) return;
            Log("舞蹈模式：" + value.Label);
        }
    }

    /// <summary>舞蹈速度倍率（0.5 ~ 2.0）。</summary>
    public double DanceSpeed
    {
        get => _danceSpeed;
        set
        {
            var clamped = Math.Clamp(value, 0.5, 2.0);
            if (Math.Abs(_danceSpeed - clamped) < 0.001) return;
            _danceSpeed = clamped;
            OnPropertyChanged();
            try { if (Runtime is { } runtime) runtime.DanceSpeed = clamped; } catch { /* 忽略 */ }
        }
    }

    /// <summary>舞蹈是否在跳（由运行时 ActiveDance 推导）。</summary>
    public bool IsDanceRunning
    {
        get => _isDanceRunning;
        private set => Set(ref _isDanceRunning, value);
    }

    /// <summary>当前手势文本。</summary>
    public string ActiveGestureText
    {
        get => _activeGestureText;
        private set => Set(ref _activeGestureText, value);
    }

    /// <summary>当前表演文本。</summary>
    public string ActivePerformanceText
    {
        get => _activePerformanceText;
        private set => Set(ref _activePerformanceText, value);
    }

    /// <summary>当前舞蹈文本。</summary>
    public string ActiveDanceText
    {
        get => _activeDanceText;
        private set => Set(ref _activeDanceText, value);
    }

    /// <summary>动作卡状态行（当前在演什么 / 提示先停止演示再手调参数）。</summary>
    public string ActionStatusText
    {
        get => _actionStatusText;
        private set => Set(ref _actionStatusText, value);
    }

    /// <summary>待机随机小动作开关（更生动）。</summary>
    public bool IdleRandomGestureEnabled
    {
        get => Cfg.IdleRandomGestureEnabled;
        set
        {
            if (Cfg.IdleRandomGestureEnabled == value) return;
            Cfg.IdleRandomGestureEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
            Log(value ? "待机随机小动作：开启" : "待机随机小动作：关闭");
        }
    }

    /// <summary>待机随机小动作间隔（秒，8 ~ 60）。</summary>
    public double IdleRandomGestureIntervalSeconds
    {
        get => Math.Clamp(Cfg.IdleRandomGestureIntervalSeconds, 8, 60);
        set
        {
            var clamped = Math.Clamp(value, 8, 60);
            if (Math.Abs(Cfg.IdleRandomGestureIntervalSeconds - clamped) < 0.001) return;
            Cfg.IdleRandomGestureIntervalSeconds = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }
}
