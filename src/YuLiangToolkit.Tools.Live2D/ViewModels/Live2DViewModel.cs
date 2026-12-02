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

/// <summary>
/// 「Live2D 桌宠」工具页的 ViewModel：模型加载 / 参数调试 / 动作表情 / 物理 / 桌宠开关。
/// 加载完成前是「正在加载模型…」的占位状态；模型运行时由 <see cref="Live2DSession"/> 持有。
/// </summary>
public sealed partial class Live2DViewModel : ToolViewModelBase
{
    private Live2DSession _session = Live2DSession.Current;

    // 表情卡已从「单选」改成「多选叠加」：不再维护单选激活字段 —— 每一行的高亮状态直接由
    // runtime.IsExpressionActive(该行表情) 现算（见 RefreshExpressionStates），所以
    // 桌宠双击随机表情 / AI 联动表情 / 组合预设套用之后，工具页的高亮都会自己跟上。
    private bool _isLoading;
    private bool _isLoaded;
    private double _loadProgress;
    private string _loadProgressText = "0%";
    private string _loadErrorText = "";
    private string _modelName = "（未加载）";
    private string _currentModelSourceText = "内置模型（DeepSeek 大肥鱼）";
    private string _previewStatsText = "—";
    private string _selectedDrawableText = "（点击预览里的模型可命中网格 / 部件名）";
    private int _selectedDrawableIndex = -1;
    private string _parameterSearchText = "";
    private string _parameterTotalText = "0 个参数";
    private string _partTotalText = "0 个部件";
    private string _motionSummaryText = "0 个动作";
    private string _expressionSummaryText = "0 个表情";
    private string _currentMotionName = "（无）";
    private string _motionTimeText = "0.0 / 0.0 s";
    private double _motionProgress;
    private bool _isMotionPlaying;
    private string _lastScreenshotText = "（还没有截图）";
    private string _eyeTargetText = "眼控：—";
    private OptionItem<string>? _selectedIdleMotion;

    // ===== 摄像头面部动捕 =====
    private OptionItem<string>? _selectedMocapCamera;
    private bool _isCameraEnumerating;
    private string _cameraListSummary = "还没枚举摄像头（打开页面后自动枚举）";
    private string _mocapStatusText = "动捕未启用（打开开关后才会激活摄像头）";
    private string _mocapErrorText = "";
    private bool _isMocapRunning;
    private DispatcherTimer? _mocapApplyTimer;

    // ===== 身体晃动测试 =====
    private OptionItem<string>? _selectedSwayMode;
    private string _swayValuesText = "（模型加载后这里显示参数实时值）";
    private string _swayDemoRemainingText = "没在演示（点「摇一摇」演示 3 秒）";

    // ===== 音乐跟唱 · 律动 =====
    private OptionItem<string>? _selectedMusicMode;
    private string _musicStatusText = "未启用（打开开关后会采集系统正在播放的声音）";
    private string _musicConfidenceText = "置信度 —";
    private string _musicMediaText = "媒体：—";
    private string _musicErrorText = "";
    private string _musicPitchText = "音高 —";
    private string _musicBpmText = "BPM —";
    private string _musicBodyLeanText = "身体倾斜 +0.00°";
    private double? _leanOverrideDegrees;
    private double _musicRms;
    private double _musicVocalScore;
    private double _musicConfidence;
    private double _musicBeatStrength;
    private double _musicCenterRatio;
    private double _musicSyllabic;

    // ===== 手臂 & 姿势 / 动作演示 =====
    private readonly List<ArmParameterRowViewModel> _armRows = new();
    private string _actionStatusText = "动作：无（可点手势 / 表演 / 跳舞，或交给待机随机小动作）";
    private OptionItem<string>? _selectedDanceMode;
    private double _danceSpeed = 1.0;
    private bool _isDanceRunning;
    private string _activeGestureText = "手势：—";
    private string _activePerformanceText = "表演：—";
    private string _activeDanceText = "舞蹈：—";

    // ===== 说话 / 轻对话（默认微软 Edge 在线软妹音，断网回退 Windows 本地 TTS） =====
    private OptionItem<string>? _selectedVoice;
    private bool _voicesLoaded;
    private string _speechVoiceError = "";
    private string _speechInput = "";
    private string _speechStatusText = "还没说话（默认微软 Edge 在线软妹音；只发送文本、不保存音频）";
    private bool _isSpeaking;
    private double _speechMouthOpen;

    // ===== 🤖 AI 聊天 · 好感度（DeepSeek） =====
    private string? _aiApiKeyCache;          // API Key 明文缓存（只在内存；避免每次读属性都解密）
    private bool _aiApiKeyLoaded;            // 是否已经从会话 / 配置里读过一次明文
    private bool _aiAffectionUpdating;       // 滑杆写好感度期间置位：防止会话事件回写把滑杆抢回去抖动
    private string _aiTestResultText = "还没测试过连接";
    private OptionItem<string>? _selectedAiThinking;
    private OptionItem<string>? _selectedAiPersona;
    private OptionItem<string>? _selectedAiAddress;
    private OptionItem<string>? _selectedAiSelf;

    // ===== 🍙 养成：饥饿 · 金币 · 每日任务（投喂） =====
    private bool _careFullnessUpdating;      // 滑杆写饱食度期间置位：防止会话事件回写把滑杆抢回去抖动
    private bool _careSubscribed;            // 是否已订阅养成服务的 StateChanged / NoticeRaised（只订一次）
    private int _careNoticeRevision;         // 提示序号：买 / 扔失败时判断服务有没有给出更具体的原因
    private string _careActionText = "还没操作过：买饭团 / 扔出去的结果会显示在这里";

    public Live2DViewModel() : base(Live2DTool.ToolId)
    {
        Cfg = LoadConfig<Live2DConfig>();
        Cfg.PropertyChanged += OnConfigChanged;

        // 旧版「锁定面部参数」是整卡一把锁，会连头部一起冻结（摇一摇 / 前后摇的点头动不了）；
        // 现在拆成 头部 / 眼睛 / 嘴 / 舌头 四个分组锁 —— 老配置读到 true 就一次性转过去再归 false。
        if (Cfg.FaceOverrideEnabled)
        {
            Cfg.FaceHeadOverrideEnabled = true;
            Cfg.FaceEyeOverrideEnabled = true;
            Cfg.FaceMouthOverrideEnabled = true;
            Cfg.FaceTongueOverrideEnabled = true;
            Cfg.FaceOverrideEnabled = false;
        }

        _selectedSwayMode = SwayModeOptions.FirstOrDefault(option =>
                                string.Equals(option.Value, Cfg.BodySwayMode, StringComparison.Ordinal))
                            ?? SwayModeOptions[0];
        _selectedMusicMode = MusicModeOptions.FirstOrDefault(option =>
                                string.Equals(option.Value, Cfg.MusicReactiveMode, StringComparison.Ordinal))
                            ?? MusicModeOptions[0];

        ReloadModelCommand = new RelayCommand(_ => Session.ReloadModel());
        ChooseModelFolderCommand = new RelayCommand(_ => ChooseModelFolder());
        UseBuiltInModelCommand = new RelayCommand(_ => UseBuiltInModel());
        OpenModelFolderCommand = new RelayCommand(_ => OpenModelFolder());
        ResetParametersCommand = new RelayCommand(_ => ResetAllParameters());
        ResetPartsCommand = new RelayCommand(_ => ResetAllParts());
        PlayMotionCommand = new RelayCommand(parameter => PlayMotion(parameter as MotionRowViewModel));
        StopMotionCommand = new RelayCommand(_ => StopMotion());
        ToggleExpressionCommand = new RelayCommand(parameter => ToggleExpression(parameter as ExpressionRowViewModel));
        ClearExpressionsCommand = new RelayCommand(_ => ClearAllExpressions());
        ApplyExpressionPresetCommand = new RelayCommand(parameter => ApplyExpressionPreset(parameter as ExpressionPresetItem));
        BuildExpressionPresets();
        ToggleGestureChipCommand = new RelayCommand(parameter => ToggleGestureChip(parameter as ActionChipViewModel));
        TogglePetCommand = new RelayCommand(_ => Session.TogglePet());
        CenterPetCommand = new RelayCommand(_ => Session.CenterPet());
        ResetPetPositionCommand = new RelayCommand(_ => Session.ResetPetPosition());
        TakeScreenshotCommand = new RelayCommand(_ => TakeScreenshot());
        OpenScreenshotFolderCommand = new RelayCommand(_ => OpenScreenshotFolder());
        ClearLogCommand = new RelayCommand(_ => ClearLog());
        ClearSelectedDrawableCommand = new RelayCommand(_ => SetPickedDrawable(-1, "", ""));
        RefreshCamerasCommand = new AsyncRelayCommand(_ => EnsureCamerasLoadedAsync(force: true));
        ResetMocapCalibrationCommand = new RelayCommand(_ => Session.ResetMocapCalibration());
        CalibrateMocapNeutralCommand = new RelayCommand(_ => Session.CalibrateMocapNeutralPosition());
        ShakeSwayCommand = new RelayCommand(_ => ShakeSway());
        StopSwayCommand = new RelayCommand(_ => StopSway());
        ApplyFacePresetCommand = new RelayCommand(parameter => ApplyFacePreset(parameter as string ?? "tongue"));
        SaveFacePresetCommand = new RelayCommand(_ => SaveModulePreset("face"));
        ApplyFaceSavedPresetCommand = new RelayCommand(_ => ApplyModulePreset("face"));
        SaveBodyPresetCommand = new RelayCommand(_ => SaveModulePreset("body"));
        ApplyBodySavedPresetCommand = new RelayCommand(_ => ApplyModulePreset("body"));
        SaveArmPresetCommand = new RelayCommand(_ => SaveModulePreset("arms"));
        ApplyArmSavedPresetCommand = new RelayCommand(_ => ApplyModulePreset("arms"));

        // ===== 手臂 & 姿势 / 动作演示 =====
        PlayGestureCommand = new RelayCommand(parameter => PlayGesture(parameter as string));
        PlayPerformanceCommand = new RelayCommand(parameter => PlayPerformance(parameter as string));
        StartDanceCommand = new RelayCommand(_ => StartDance());
        StopDanceCommand = new RelayCommand(_ => Session.StopDance());
        StopAllDemosCommand = new RelayCommand(_ => StopAllDemos());
        RandomActionCommand = new RelayCommand(_ => Session.RandomAction());
        TryVoiceCommand = new RelayCommand(_ => SpeakText("你好呀，我是大肥鱼～"));
        SpeakCommand = new RelayCommand(_ => SpeakText(SpeechInput));
        StopSpeakingCommand = new RelayCommand(_ => Session.StopSpeaking());
        RandomSayCommand = new RelayCommand(_ => SpeakText(PickRandomSpeechLine()));
        SpeakPresetCommand = new RelayCommand(parameter => SpeakText(parameter as string));
        SendChatCommand = new RelayCommand(_ => SendChat());
        ClearChatCommand = new RelayCommand(_ => ChatMessages.Clear());

        // ===== 🤖 AI 聊天 · 好感度（DeepSeek） =====
        OpenAiChatWindowCommand = new RelayCommand(_ => Session.ToggleAiChatWindow());
        TestAiConnectionCommand = new AsyncRelayCommand(_ => TestAiConnectionAsync());
        ClearAiConversationCommand = new RelayCommand(_ => ClearAiConversation());
        ResetAiAffectionCommand = new RelayCommand(_ => ResetAiAffection());
        ClearAiApiKeyCommand = new RelayCommand(_ => AiApiKey = "");

        _selectedDanceMode = DanceModeOptions[0];
        _selectedVoice = null;

        Session.PetVisibilityChanged += OnPetVisibilityChanged;
        Session.StateChanged += OnSessionStateChanged;
        Session.MocapStateChanged += OnMocapStateChanged;

        // AI 聊天：先建好下拉选项（人格 / 称呼 / 思考强度），再订阅会话状态变化
        BuildAiOptions();
        Session.AiChatStateChanged += OnAiChatStateChanged;

        // ===== 🍙 养成：饥饿 · 金币 · 每日任务（投喂） =====
        BuyRiceBallCommand = new RelayCommand(parameter => BuyRiceBall(ToRiceBallKind(parameter)));
        SpawnRiceBallCommand = new RelayCommand(parameter => SpawnRiceBall(ToRiceBallKind(parameter)));
        OpenCareChatCommand = new RelayCommand(_ => Session.ToggleAiChatWindow());
        BuildCareRows();

        // 养成状态（饱食度 / 金币 / 库存 / 今日任务）每 2 秒由会话结算一次，变了就刷新界面。
        // 注意：会话的养成服务是懒创建的，页面创建 ViewModel 时 Session.ViewModel 还没指过来
        //（EnsureViewModel 正在 new 本对象），此时访问 Session.Care 可能又触发一次创建；
        // 所以这里只在会话已就绪时订阅，页面 Loaded 后还会调 ReloadCare() 再兜一次。
        if (Session.ViewModel is not null) EnsureCareSubscribed();
    }

    // ===================== 基础设施 =====================

    /// <summary>模型运行时所在的会话（页面与桌宠共用）。</summary>
    public Live2DSession Session
    {
        get => _session;
        internal set => _session = value;
    }

    /// <summary>工具配置（自动保存）。</summary>
    public Live2DConfig Cfg { get; }

    /// <summary>当前模型运行时（没加载为 null）。</summary>
    public ModelRuntime? Runtime => Session.Runtime;

    // ===================== 分页导航（工具页右侧设置区） =====================

    /// <summary>
    /// 右侧设置区当前停留的分页（0 模型 / 1 动作表情 / 2 面部身体 / 3 驱动动捕 / 4 说话AI / 5 桌宠养成）。
    /// 记在配置里：下次打开工具页停在同一页。
    /// </summary>
    public int SelectedTab
    {
        get => Math.Clamp(Cfg.SelectedTabIndex, 0, 5);
        set
        {
            var clamped = Math.Clamp(value, 0, 5);
            if (Cfg.SelectedTabIndex == clamped) return;
            Cfg.SelectedTabIndex = clamped;
            OnPropertyChanged();
        }
    }

    // ===================== 加载状态 =====================

    /// <summary>是否正在加载模型。</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    /// <summary>模型是否加载完成。</summary>
    public bool IsLoaded
    {
        get => _isLoaded;
        private set => Set(ref _isLoaded, value);
    }

    /// <summary>加载进度 0~1。</summary>
    public double LoadProgress
    {
        get => _loadProgress;
        private set => Set(ref _loadProgress, Math.Clamp(value, 0, 1));
    }

    /// <summary>加载进度文本。</summary>
    public string LoadProgressText
    {
        get => _loadProgressText;
        private set => Set(ref _loadProgressText, value);
    }

    /// <summary>加载失败原因（空 = 没有错误）。</summary>
    public string LoadErrorText
    {
        get => _loadErrorText;
        private set
        {
            if (!Set(ref _loadErrorText, value)) return;
            OnPropertyChanged(nameof(HasLoadError));
        }
    }

    /// <summary>是否有加载错误（控制错误提示条的显示）。</summary>
    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadErrorText);

    /// <summary>加载状态的一句话（顶部状态条 / 信息卡共用）。</summary>
    public string ModelStatusText
    {
        get
        {
            if (IsLoading) return $"正在加载模型… {LoadProgressText}";
            if (HasLoadError) return "模型加载失败：" + LoadErrorText;
            if (IsLoaded) return $"模型已加载：{ModelName}";
            return "模型未加载";
        }
    }

    /// <summary>模型名。</summary>
    public string ModelName
    {
        get => _modelName;
        private set => Set(ref _modelName, value);
    }

    /// <summary>当前模型来源的一句话（内置 / 自定义文件夹）。</summary>
    public string CurrentModelSourceText
    {
        get => _currentModelSourceText;
        private set => Set(ref _currentModelSourceText, value);
    }

    /// <summary>内置模型所在目录（exe 旁边 Live2D\Models\DeepSeek）。</summary>
    public string BuiltInModelPathText => Live2DModelAsset.BuiltInModelDirectory;

    /// <summary>模型信息卡里的信息行。</summary>
    public ObservableCollection<ModelInfoRow> InfoRows { get; } = new();

    // ===================== 参数 / 部件 =====================

    /// <summary>参数搜索框内容（按参数 Id / 中文名过滤，命中的分组自动展开）。</summary>
    public string ParameterSearchText
    {
        get => _parameterSearchText;
        set
        {
            if (!Set(ref _parameterSearchText, value ?? "")) return;
            BuildParameterGroups();
        }
    }

    /// <summary>参数分组列表（cdi3 分组，折叠时按需生成行）。</summary>
    public ObservableCollection<ParameterGroupViewModel> ParameterGroups { get; } = new();

    /// <summary>参数统计文本。</summary>
    public string ParameterTotalText
    {
        get => _parameterTotalText;
        private set => Set(ref _parameterTotalText, value);
    }

    /// <summary>部件分组列表。</summary>
    public ObservableCollection<PartGroupViewModel> PartGroups { get; } = new();

    /// <summary>部件统计文本。</summary>
    public string PartTotalText
    {
        get => _partTotalText;
        private set => Set(ref _partTotalText, value);
    }

    // ===================== 动作 / 表情 =====================

    /// <summary>动作列表。</summary>
    public ObservableCollection<MotionRowViewModel> Motions { get; } = new();

    /// <summary>动作统计文本。</summary>
    public string MotionSummaryText
    {
        get => _motionSummaryText;
        private set => Set(ref _motionSummaryText, value);
    }

    /// <summary>当前动作名。</summary>
    public string CurrentMotionName
    {
        get => _currentMotionName;
        private set => Set(ref _currentMotionName, value);
    }

    /// <summary>当前动作时间文本（已播 / 总时长）。</summary>
    public string MotionTimeText
    {
        get => _motionTimeText;
        private set => Set(ref _motionTimeText, value);
    }

    /// <summary>当前动作进度 0~1。</summary>
    public double MotionProgress
    {
        get => _motionProgress;
        private set => Set(ref _motionProgress, Math.Clamp(value, 0, 1));
    }

    /// <summary>当前是否有动作在播。</summary>
    public bool IsMotionPlaying
    {
        get => _isMotionPlaying;
        private set => Set(ref _isMotionPlaying, value);
    }

    /// <summary>待机动作下拉选项（第一项 = 自动）。</summary>
    public ObservableCollection<OptionItem<string>> IdleMotionOptions { get; } = new();

    /// <summary>当前选中的待机动作。</summary>
    public OptionItem<string>? SelectedIdleMotion
    {
        get => _selectedIdleMotion;
        set
        {
            if (!Set(ref _selectedIdleMotion, value) || value is null) return;
            Cfg.IdleMotion = value.Value;
            Session.ApplyRuntimeSettings();
            Log(value.Value.Length == 0 ? "待机动作：自动选择" : $"待机动作：{value.Value}");
        }
    }

    /// <summary>
    /// 表情全表（加载模型时按 <c>runtime.Expressions</c> 建好；界面按下面的两个分组显示，
    /// 这里主要用来数总数 / 给其它地方按名字找行）。
    /// </summary>
    public ObservableCollection<ExpressionRowViewModel> Expressions { get; } = new();

    /// <summary>
    /// 「表情 / 姿势」分组（脸红、爱心眼、前倾、竖食指…）：会改五官或身体姿势，叠着用就是表情组合。
    /// </summary>
    public ObservableCollection<ExpressionRowViewModel> ExpressionGroupRows { get; } = new();

    /// <summary>
    /// 「装饰」分组（兔牙、眼镜、衣服、裙子、脱鞋、尾巴、钢盆、加载、体型…）：
    /// 属于穿戴 / 摆件类，用户要求跟表情分开摆，免得和五官表情混在一起找。
    /// </summary>
    public ObservableCollection<ExpressionRowViewModel> DecorationRows { get; } = new();

    /// <summary>
    /// 组合预设（一键套用：先全部清除，再逐个叠加）。按钮由界面按这个集合生成，加预设只改这里。
    /// </summary>
    public ObservableCollection<ExpressionPresetItem> ExpressionPresets { get; } = new();

    /// <summary>
    /// 「表情 / 姿势」分组里的手势按钮：举手（搭胸）/ 竖起食指 / 狗尾草（作者原生手势）。
    /// 点一下播放，约 3 秒后自动播退出动作还原（也可以再点一次立刻还原）。
    /// </summary>
    public IReadOnlyList<ActionChipViewModel> GestureChips { get; } = new[]
    {
        new ActionChipViewModel("抱胸致意", "举手（搭胸）"),
        new ActionChipViewModel("竖起食指", "竖起食指"),
        new ActionChipViewModel("拿起狗尾草", "狗尾草"),
    };

    /// <summary>表情区手势按钮：播放 / 再点还原。</summary>
    public RelayCommand ToggleGestureChipCommand { get; }

    /// <summary>表情统计文本（「N 个表情 · 已激活 M 个」）。</summary>
    public string ExpressionSummaryText
    {
        get => _expressionSummaryText;
        private set => Set(ref _expressionSummaryText, value);
    }

    // ===================== 调试 / 预览 =====================

    /// <summary>预览左下角的统计文本（FPS / 网格 / 三角形 / 耗时）。</summary>
    public string PreviewStatsText
    {
        get => _previewStatsText;
        private set => Set(ref _previewStatsText, value);
    }

    /// <summary>点击预览后命中的网格说明（给预览下方一行显示 + 日志）。</summary>
    public string SelectedDrawableText
    {
        get => _selectedDrawableText;
        private set => Set(ref _selectedDrawableText, value);
    }

    /// <summary>当前选中的网格下标（-1 = 没选；渲染器用它做高亮 / 蒙版缓冲可视化）。</summary>
    public int SelectedDrawableIndex
    {
        get => _selectedDrawableIndex;
        private set
        {
            if (!Set(ref _selectedDrawableIndex, value)) return;
            OnPropertyChanged(nameof(HighlightDrawableIndex));
            OnPropertyChanged(nameof(MaskBufferDrawableIndex));
            OnPropertyChanged(nameof(HasSelectedDrawable));
        }
    }

    /// <summary>要传给 <see cref="RenderOptions.HighlightDrawableIndex"/> 的值（-1 = 不高亮）。</summary>
    public int HighlightDrawableIndex => Cfg.HighlightPickedDrawable ? SelectedDrawableIndex : -1;

    /// <summary>要传给 <see cref="RenderOptions.ShowMaskBufferForDrawableIndex"/> 的值（-1 = 不显示）。</summary>
    public int MaskBufferDrawableIndex => Cfg.ShowMaskBuffer ? SelectedDrawableIndex : -1;

    /// <summary>是否已经点中一个网格（控制「清除高亮」按钮的显隐）。</summary>
    public bool HasSelectedDrawable => SelectedDrawableIndex >= 0;

    /// <summary>眼睛跟随的当前目标文本（预览左下角显示，验证眼控换算是准的）。</summary>
    public string EyeTargetText
    {
        get => _eyeTargetText;
        private set => Set(ref _eyeTargetText, value);
    }

    /// <summary>预览背景是否棋盘格（绑定 + 渲染前的代码都读它，保证两边同步）。</summary>
    public bool PreviewCheckerboard
    {
        get => Cfg.PreviewCheckerboard;
        set
        {
            if (Cfg.PreviewCheckerboard == value) return;
            Cfg.PreviewCheckerboard = value;
            OnPropertyChanged();
        }
    }

    /// <summary>预览左下角是否显示统计。</summary>
    public bool ShowPreviewStats
    {
        get => Cfg.ShowPreviewStats;
        set
        {
            if (Cfg.ShowPreviewStats == value) return;
            Cfg.ShowPreviewStats = value;
            OnPropertyChanged();
        }
    }

    /// <summary>调试：画网格包围盒。</summary>
    public bool ShowDrawableBounds
    {
        get => Cfg.ShowDrawableBounds;
        set
        {
            if (Cfg.ShowDrawableBounds == value) return;
            Cfg.ShowDrawableBounds = value;
            OnPropertyChanged();
        }
    }

    /// <summary>调试：蒙版范围染红。</summary>
    public bool ShowMaskRanges
    {
        get => Cfg.ShowMaskRanges;
        set
        {
            if (Cfg.ShowMaskRanges == value) return;
            Cfg.ShowMaskRanges = value;
            OnPropertyChanged();
        }
    }

    /// <summary>调试：高亮点击命中的网格。</summary>
    public bool HighlightPickedDrawable
    {
        get => Cfg.HighlightPickedDrawable;
        set
        {
            if (Cfg.HighlightPickedDrawable == value) return;
            Cfg.HighlightPickedDrawable = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HighlightDrawableIndex));
        }
    }

    /// <summary>调试：蒙版缓冲可视化。</summary>
    public bool ShowMaskBuffer
    {
        get => Cfg.ShowMaskBuffer;
        set
        {
            if (Cfg.ShowMaskBuffer == value) return;
            Cfg.ShowMaskBuffer = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MaskBufferDrawableIndex));
        }
    }

    /// <summary>渲染分辨率倍率（只影响测试页预览）。</summary>
    public double RenderScale
    {
        get => Math.Clamp(Cfg.RenderScale, 0.5, 1.5);
        set
        {
            var clamped = Math.Clamp(value, 0.5, 1.5);
            if (Math.Abs(Cfg.RenderScale - clamped) < 0.0001) return;
            Cfg.RenderScale = clamped;
            OnPropertyChanged();
        }
    }

    /// <summary>动作淡入淡出时长（秒）。</summary>
    public double MotionFadeSeconds
    {
        get => Math.Clamp(Cfg.MotionFadeSeconds, 0, 2);
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (Math.Abs(Cfg.MotionFadeSeconds - clamped) < 0.0001) return;
            Cfg.MotionFadeSeconds = clamped;
            OnPropertyChanged();
        }
    }

    /// <summary>表情淡入淡出时长（秒）。</summary>
    public double ExpressionFadeSeconds
    {
        get => Math.Clamp(Cfg.ExpressionFadeSeconds, 0, 2);
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (Math.Abs(Cfg.ExpressionFadeSeconds - clamped) < 0.0001) return;
            Cfg.ExpressionFadeSeconds = clamped;
            OnPropertyChanged();
        }
    }

    // ===================== 运行时设置（改一下就推给 ModelRuntime） =====================

    /// <summary>启用物理。</summary>
    public bool PhysicsEnabled
    {
        get => Cfg.PhysicsEnabled;
        set
        {
            if (Cfg.PhysicsEnabled == value) return;
            Cfg.PhysicsEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>物理强度倍率（0 ~ 1，1 = 原始幅度）。</summary>
    public double PhysicsStrength
    {
        get => Cfg.PhysicsStrength;
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(Cfg.PhysicsStrength - clamped) < 0.0001) return;
            Cfg.PhysicsStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>启用待机动画。</summary>
    public bool IdleEnabled
    {
        get => Cfg.IdleEnabled;
        set
        {
            if (Cfg.IdleEnabled == value) return;
            Cfg.IdleEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>自动眨眼。</summary>
    public bool AutoBlink
    {
        get => Cfg.AutoBlink;
        set
        {
            if (Cfg.AutoBlink == value) return;
            Cfg.AutoBlink = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>眼睛 / 头部是否跟随鼠标。</summary>
    public bool EyeTracking
    {
        get => Cfg.EyeTracking;
        set
        {
            if (Cfg.EyeTracking == value) return;
            Cfg.EyeTracking = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>做动作 / 互动 / 观察时暂停鼠标跟随（默认开）。</summary>
    public bool EyeTrackingPauseOnAction
    {
        get => Cfg.EyeTrackingPauseOnAction;
        set
        {
            if (Cfg.EyeTrackingPauseOnAction == value) return;
            Cfg.EyeTrackingPauseOnAction = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>跟随平滑度。</summary>
    public double EyeTrackingSmoothing
    {
        get => Cfg.EyeTrackingSmoothing;
        set
        {
            var clamped = Math.Clamp(value, 0.05, 1);
            if (Math.Abs(Cfg.EyeTrackingSmoothing - clamped) < 0.0001) return;
            Cfg.EyeTrackingSmoothing = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>头部转动幅度倍率。</summary>
    public double EyeTrackingHeadStrength
    {
        get => Cfg.EyeTrackingHeadStrength;
        set
        {
            var clamped = Math.Clamp(value, 0.2, 1.5);
            if (Math.Abs(Cfg.EyeTrackingHeadStrength - clamped) < 0.0001) return;
            Cfg.EyeTrackingHeadStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>眼球转动幅度倍率。</summary>
    public double EyeTrackingEyeStrength
    {
        get => Cfg.EyeTrackingEyeStrength;
        set
        {
            var clamped = Math.Clamp(value, 0.2, 1.5);
            if (Math.Abs(Cfg.EyeTrackingEyeStrength - clamped) < 0.0001) return;
            Cfg.EyeTrackingEyeStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>身体 / 腰部跟随幅度倍率。</summary>
    public double EyeTrackingBodyStrength
    {
        get => Cfg.EyeTrackingBodyStrength;
        set
        {
            var clamped = Math.Clamp(value, 0, 1.5);
            if (Math.Abs(Cfg.EyeTrackingBodyStrength - clamped) < 0.0001) return;
            Cfg.EyeTrackingBodyStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>鼠标跟随：横向灵敏度（0.3 ~ 3；越大左右看越灵敏）。</summary>
    public double EyeTrackingHorizontalGain
    {
        get => Math.Clamp(Cfg.EyeTrackingHorizontalGain, 0.3, 3);
        set
        {
            var clamped = Math.Clamp(value, 0.3, 3);
            if (Math.Abs(Cfg.EyeTrackingHorizontalGain - clamped) < 0.0001) return;
            Cfg.EyeTrackingHorizontalGain = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>鼠标跟随：抬头灵敏度（0.3 ~ 3；鼠标在画布上方时用）。</summary>
    public double EyeTrackingUpGain
    {
        get => Math.Clamp(Cfg.EyeTrackingUpGain, 0.3, 3);
        set
        {
            var clamped = Math.Clamp(value, 0.3, 3);
            if (Math.Abs(Cfg.EyeTrackingUpGain - clamped) < 0.0001) return;
            Cfg.EyeTrackingUpGain = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>鼠标跟随：低头灵敏度（0.3 ~ 3；鼠标在画布下方时用，向下看跟不到就调大这个）。</summary>
    public double EyeTrackingDownGain
    {
        get => Math.Clamp(Cfg.EyeTrackingDownGain, 0.3, 3);
        set
        {
            var clamped = Math.Clamp(value, 0.3, 3);
            if (Math.Abs(Cfg.EyeTrackingDownGain - clamped) < 0.0001) return;
            Cfg.EyeTrackingDownGain = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>鼠标跟随：纵向偏移（-0.5 ~ 0.5；整体偏上 / 偏下一点点）。</summary>
    public double EyeTrackingVerticalOffset
    {
        get => Math.Clamp(Cfg.EyeTrackingVerticalOffset, -0.5, 0.5);
        set
        {
            var clamped = Math.Clamp(value, -0.5, 0.5);
            if (Math.Abs(Cfg.EyeTrackingVerticalOffset - clamped) < 0.0001) return;
            Cfg.EyeTrackingVerticalOffset = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>全身轻晃（以脚为支点，渲染层整身左右轻倾；不是扭腰）。</summary>
    public bool BodyLeanEnabled
    {
        get => Cfg.BodyLeanEnabled;
        set
        {
            if (Cfg.BodyLeanEnabled == value) return;
            Cfg.BodyLeanEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
            StatusText = value ? "全身轻晃已开启（以脚为轴整身轻倾）" : "全身轻晃已关闭（角度会平滑归零）";
        }
    }

    /// <summary>帧率上限（15 / 30 / 60）。</summary>
    public int FpsLimit
    {
        get => Math.Clamp(Cfg.FpsLimit, 15, 60);
        set
        {
            var normalized = value switch { <= 15 => 15, <= 30 => 30, _ => 60 };
            if (Cfg.FpsLimit == normalized) return;
            Cfg.FpsLimit = normalized;
            OnPropertyChanged();
            Session.ApplyFrameRate();
        }
    }

    /// <summary>纹理最大尺寸（重新加载模型后生效）。</summary>
    public int TextureMaxSize
    {
        get => Cfg.TextureMaxSize;
        set
        {
            if (Cfg.TextureMaxSize == value) return;
            Cfg.TextureMaxSize = value;
            OnPropertyChanged();
            StatusText = "纹理尺寸改完点「重新加载模型」生效";
        }
    }

    /// <summary>帧率选项。</summary>
    public IReadOnlyList<OptionItem<int>> FpsOptions { get; } = OptionItem.From(
        (15, "15 fps（省电）"),
        (30, "30 fps（推荐）"),
        (60, "60 fps（丝滑）"));

    /// <summary>纹理尺寸选项。</summary>
    public IReadOnlyList<OptionItem<int>> TextureSizeOptions { get; } = OptionItem.From(
        (1024, "1024（低配）"),
        (2048, "2048（推荐）"),
        (4096, "4096（原始精度）"));

    /// <summary>预览渲染倍率选项。</summary>
    public IReadOnlyList<OptionItem<double>> RenderScaleOptions { get; } = OptionItem.From(
        (0.5, "0.5×（最省）"),
        (0.75, "0.75×"),
        (1.0, "1.0×（推荐）"),
        (1.25, "1.25×"),
        (1.5, "1.5×（最清晰）"));

    // ===================== 桌宠 =====================

    /// <summary>桌宠窗口是否显示着。</summary>
    public bool IsPetVisible => Session.IsPetVisible;

    /// <summary>桌宠开关按钮的文案。</summary>
    public string PetButtonText => IsPetVisible ? "隐藏桌宠" : "显示桌宠";

    /// <summary>桌宠状态文本（显示中 / 未显示）。</summary>
    public string PetStateText => IsPetVisible ? "显示中" : "未显示";

    /// <summary>桌宠窗口宽度（160 ~ 2000，= 模型显示宽度；窗口可以比屏幕高，改一下立刻套到桌宠窗口）。</summary>
    public double PetWidth
    {
        get => Math.Clamp(Cfg.PetWidth, PetViewport.MinWindowWidth, PetViewport.MaxWindowWidth);
        set
        {
            var clamped = Math.Clamp(value, PetViewport.MinWindowWidth, PetViewport.MaxWindowWidth);
            if (Math.Abs(Cfg.PetWidth - clamped) < 0.1) return;
            Cfg.PetWidth = clamped;
            OnPropertyChanged();
            Session.ApplyPetConfig();
        }
    }

    /// <summary>桌宠不透明度（0.2 ~ 1）。</summary>
    public double PetOpacity
    {
        get => Math.Clamp(Cfg.PetOpacity, 0.2, 1);
        set
        {
            var clamped = Math.Clamp(value, 0.2, 1);
            if (Math.Abs(Cfg.PetOpacity - clamped) < 0.001) return;
            Cfg.PetOpacity = clamped;
            OnPropertyChanged();
            Session.ApplyPetConfig();
        }
    }

    /// <summary>
    /// 桌宠是否置顶显示（默认开）。关掉后桌宠落在普通窗口层级，不会盖在其他窗口上方。
    /// 改完立刻套到桌宠窗口（不用重开桌宠）。
    /// </summary>
    public bool PetTopMost
    {
        get => Cfg.PetTopMost;
        set
        {
            if (Cfg.PetTopMost == value) return;
            Cfg.PetTopMost = value;
            OnPropertyChanged();
            Session.ApplyPetConfig();
            Log(value ? "桌宠：置顶显示（会盖在窗口上方）" : "桌宠：取消置顶（可被其他窗口盖住）");
        }
    }

    // ===================== 桌宠鼠标互动玩法 / 待机灵动（设置推给运行时） =====================

    /// <summary>鼠标互动玩法（点击 / 摸头 / 捏脸 / 换表情等热区互动）。</summary>
    public bool PetInteractionEnabled
    {
        get => Cfg.PetInteractionEnabled;
        set
        {
            if (Cfg.PetInteractionEnabled == value) return;
            Cfg.PetInteractionEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
            Log(value ? "桌宠互动玩法：开启" : "桌宠互动玩法：关闭");
        }
    }

    /// <summary>互动时说话（按热区随机软妹台词，语音 + 气泡 + 口型）。</summary>
    public bool PetInteractionVoiceEnabled
    {
        get => Cfg.PetInteractionVoiceEnabled;
        set
        {
            if (Cfg.PetInteractionVoiceEnabled == value) return;
            Cfg.PetInteractionVoiceEnabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>拖拽桌宠时给头发 / 裙子物理一个惯性（甩起来）。</summary>
    public bool PetDragPhysicsEnabled
    {
        get => Cfg.PetDragPhysicsEnabled;
        set
        {
            if (Cfg.PetDragPhysicsEnabled == value) return;
            Cfg.PetDragPhysicsEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>待机随机表情（比默认待机更活）。</summary>
    public bool PetIdleExpressionEnabled
    {
        get => Cfg.PetIdleExpressionEnabled;
        set
        {
            if (Cfg.PetIdleExpressionEnabled == value) return;
            Cfg.PetIdleExpressionEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>全局快捷键开关（Ctrl+Alt+L 切鼠标穿透 / Ctrl+Alt+0 退出）。</summary>
    public bool PetHotkeysEnabled
    {
        get => Cfg.PetHotkeysEnabled;
        set
        {
            if (Cfg.PetHotkeysEnabled == value) return;
            Cfg.PetHotkeysEnabled = value;
            OnPropertyChanged();
            Session.ApplyPetConfig();
            Log(value ? "桌宠全局快捷键：开启（Ctrl+Alt+L 穿透 / Ctrl+Alt+0 退出）" : "桌宠全局快捷键：关闭");
        }
    }

    /// <summary>待机小动作间隔（8 ~ 30 秒；越小越活泼、越费一点 CPU）。</summary>
    public double PetIdleActionIntervalSeconds
    {
        get => Math.Clamp(Cfg.PetIdleActionIntervalSeconds, 8, 30);
        set
        {
            var clamped = Math.Clamp(value, 8, 30);
            if (Math.Abs(Cfg.PetIdleActionIntervalSeconds - clamped) < 0.001) return;
            Cfg.PetIdleActionIntervalSeconds = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    // ===================== 摄像头面部动捕 =====================

    /// <summary>摄像头设备选项（值是设备 Id，标签是设备名）。</summary>
    public ObservableCollection<OptionItem<string>> MocapCameraOptions { get; } = new();

    /// <summary>当前选中的摄像头。</summary>
    public OptionItem<string>? SelectedMocapCamera
    {
        get => _selectedMocapCamera;
        set
        {
            if (!Set(ref _selectedMocapCamera, value) || value is null) return;
            Cfg.MocapCameraId = value.Value;
            Cfg.MocapCameraName = value.Label;
            OnPropertyChanged();
            Log("动捕摄像头：" + value.Label);
            Session.ApplyMocapSettings();
        }
    }

    /// <summary>动捕帧率选项。</summary>
    public IReadOnlyList<OptionItem<int>> MocapFpsOptions { get; } = OptionItem.From(
        (10, "10 fps（省 CPU）"),
        (15, "15 fps（推荐）"),
        (24, "24 fps（更顺）"));

    /// <summary>是否正在枚举摄像头。</summary>
    public bool IsCameraEnumerating
    {
        get => _isCameraEnumerating;
        private set => Set(ref _isCameraEnumerating, value);
    }

    /// <summary>摄像头列表摘要（枚举结果 / 失败原因）。</summary>
    public string CameraListSummary
    {
        get => _cameraListSummary;
        private set => Set(ref _cameraListSummary, value);
    }

    /// <summary>动捕状态行（实测 FPS / 有脸 / 运行时状态都会拼进来）。</summary>
    public string MocapStatusText
    {
        get => _mocapStatusText;
        private set => Set(ref _mocapStatusText, value);
    }

    /// <summary>动捕错误文本（空 = 没错误）。</summary>
    public string MocapErrorText
    {
        get => _mocapErrorText;
        private set
        {
            if (!Set(ref _mocapErrorText, value)) return;
            OnPropertyChanged(nameof(HasMocapError));
        }
    }

    /// <summary>是否有动捕错误（控制错误提示行显隐）。</summary>
    public bool HasMocapError => !string.IsNullOrWhiteSpace(MocapErrorText);

    /// <summary>摄像头是否正在采集。</summary>
    public bool IsMocapRunning
    {
        get => _isMocapRunning;
        private set
        {
            if (Set(ref _isMocapRunning, value)) OnPropertyChanged(nameof(MocapToggleText));
        }
    }

    /// <summary>动捕开关旁边的一行小状态。</summary>
    public string MocapToggleText => Cfg.MocapEnabled
        ? (IsMocapRunning ? "动捕运行中" : "动捕已开启（等待摄像头启动）")
        : "动捕未启用";

    /// <summary>启用摄像头动捕（打开后才请求摄像头权限）。</summary>
    public bool MocapEnabled
    {
        get => Cfg.MocapEnabled;
        set
        {
            if (Cfg.MocapEnabled == value) return;
            Cfg.MocapEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MocapToggleText));
            Session.ApplyRuntimeSettings();
            Session.ApplyMocapSettings();
            StatusText = value ? "正在启动摄像头动捕…" : "已关闭摄像头动捕";
            Log(value ? "动捕：已开启（会请求摄像头权限）" : "动捕：已关闭（摄像头已释放）");
        }
    }

    /// <summary>动捕画面是否镜像（前置摄像头默认开）。</summary>
    public bool MocapMirror
    {
        get => Cfg.MocapMirror;
        set
        {
            if (Cfg.MocapMirror == value) return;
            Cfg.MocapMirror = value;
            OnPropertyChanged();
            Session.ApplyMocapSettings();   // 镜像属于采集参数 → 数据源重建
        }
    }

    /// <summary>动捕是否驱动头部转动。</summary>
    public bool MocapHeadEnabled
    {
        get => Cfg.MocapHeadEnabled;
        set
        {
            if (Cfg.MocapHeadEnabled == value) return;
            Cfg.MocapHeadEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>动捕是否驱动眨眼。</summary>
    public bool MocapBlinkEnabled
    {
        get => Cfg.MocapBlinkEnabled;
        set
        {
            if (Cfg.MocapBlinkEnabled == value) return;
            Cfg.MocapBlinkEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>动捕是否驱动张嘴。</summary>
    public bool MocapMouthEnabled
    {
        get => Cfg.MocapMouthEnabled;
        set
        {
            if (Cfg.MocapMouthEnabled == value) return;
            Cfg.MocapMouthEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>头部转动幅度倍率。</summary>
    public double MocapHeadStrength
    {
        get => Math.Clamp(Cfg.MocapHeadStrength, 0, 1.5);
        set
        {
            var clamped = Math.Clamp(value, 0, 1.5);
            if (Math.Abs(Cfg.MocapHeadStrength - clamped) < 0.001) return;
            Cfg.MocapHeadStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>眼球跟随幅度倍率。</summary>
    public double MocapEyeStrength
    {
        get => Math.Clamp(Cfg.MocapEyeStrength, 0, 1.5);
        set
        {
            var clamped = Math.Clamp(value, 0, 1.5);
            if (Math.Abs(Cfg.MocapEyeStrength - clamped) < 0.001) return;
            Cfg.MocapEyeStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>张嘴开合幅度倍率。</summary>
    public double MocapMouthStrength
    {
        get => Math.Clamp(Cfg.MocapMouthStrength, 0, 1.5);
        set
        {
            var clamped = Math.Clamp(value, 0, 1.5);
            if (Math.Abs(Cfg.MocapMouthStrength - clamped) < 0.001) return;
            Cfg.MocapMouthStrength = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>跟随平滑（0 ~ 0.9；拖动时防抖 0.5 秒再重建数据源）。</summary>
    public double MocapSmoothing
    {
        get => Math.Clamp(Cfg.MocapSmoothing, 0, 0.9);
        set
        {
            var clamped = Math.Clamp(value, 0, 0.9);
            if (Math.Abs(Cfg.MocapSmoothing - clamped) < 0.001) return;
            Cfg.MocapSmoothing = clamped;
            OnPropertyChanged();
            ScheduleMocapApply();
        }
    }

    /// <summary>动捕目标帧率（10 / 15 / 24）。</summary>
    public int MocapFps
    {
        get => Math.Clamp(Cfg.MocapFps, 10, 24);
        set
        {
            var clamped = Math.Clamp(value, 10, 24);
            if (Cfg.MocapFps == clamped) return;
            Cfg.MocapFps = clamped;
            OnPropertyChanged();
            Session.ApplyMocapSettings();
        }
    }

    /// <summary>是否生成摄像头预览帧（测试页小窗；关掉更省 CPU）。</summary>
    public bool MocapShowPreview
    {
        get => Cfg.MocapShowPreview;
        set
        {
            if (Cfg.MocapShowPreview == value) return;
            Cfg.MocapShowPreview = value;
            OnPropertyChanged();
            Log(value ? "动捕：已开启摄像头预览" : "动捕：已关闭摄像头预览（省 CPU）");
            Session.ApplyMocapSettings();
        }
    }

    /// <summary>页面 100ms 定时器调用：刷新动捕状态行 / 错误提示（不碰摄像头本身）。</summary>
    public void UpdateMocapStatus(double fps, bool running, bool hasFace, string? error)
    {
        IsMocapRunning = running;
        var errorText = error ?? "";
        if (!string.Equals(MocapErrorText, errorText, StringComparison.Ordinal)) MocapErrorText = errorText;

        if (!Cfg.MocapEnabled)
        {
            MocapStatusText = "动捕未启用（打开上面的开关后才会请求摄像头权限）";
        }
        else if (!running)
        {
            MocapStatusText = HasMocapError
                ? "摄像头未运行：" + MocapErrorText
                : "正在启动摄像头…（首次使用 Windows 会弹权限提示）";
        }
        else
        {
            var runtimeStatus = "";
            try { runtimeStatus = Runtime?.MocapStatusText ?? ""; } catch { /* 运行时没准备好 */ }
            var fpsText = fps > 0 ? $"{fps:0.0} fps" : "等待首帧";
            var faceText = hasFace ? "检测到人脸" : "未检测到人脸";
            MocapStatusText = $"运行中 · {fpsText} · {faceText}" +
                              (runtimeStatus.Length > 0 ? " · " + runtimeStatus : "");
        }

        OnPropertyChanged(nameof(MocapToggleText));
    }

    /// <summary>枚举摄像头（页面打开 / 点「刷新设备」时调用；只枚举、不打开摄像头）。</summary>
    public async Task EnsureCamerasLoadedAsync(bool force = false)
    {
        if (IsCameraEnumerating) return;
        if (!force && MocapCameraOptions.Count > 0) return;

        IsCameraEnumerating = true;
        try
        {
            var cameras = await MocapCameraSource.EnumerateCamerasAsync();
            MocapCameraOptions.Clear();
            foreach (var camera in cameras)
            {
                MocapCameraOptions.Add(new OptionItem<string>(camera.Id, camera.Name));
            }

            var preferred = cameras.FirstOrDefault(camera =>
                                string.Equals(camera.Id, Cfg.MocapCameraId, StringComparison.Ordinal))
                            ?? cameras.FirstOrDefault(camera =>
                                string.Equals(camera.Name, Cfg.MocapCameraName, StringComparison.OrdinalIgnoreCase))
                            ?? PickPreferredCamera(cameras);
            _selectedMocapCamera = preferred is null
                ? null
                : MocapCameraOptions.FirstOrDefault(option => option.Value == preferred.Id);
            OnPropertyChanged(nameof(SelectedMocapCamera));

            CameraListSummary = cameras.Count == 0
                ? "没有找到摄像头：检查设备管理器 / Windows「隐私和安全性 → 摄像头」是否允许桌面应用访问"
                : $"找到 {cameras.Count} 个摄像头：{string.Join("、", cameras.Select(camera => camera.Name))}";
            Log(CameraListSummary);
        }
        catch (Exception ex)
        {
            CameraListSummary = "枚举摄像头失败：" + ex.Message;
            Log(CameraListSummary);
        }
        finally
        {
            IsCameraEnumerating = false;
        }
    }

    /// <summary>
    /// 挑默认摄像头：优先内置摄像头（名字里带 "HD User Facing" 这类），
    /// 尽量避开 DroidCam / OBS / ManyCam 这些手机或虚拟摄像头（通常不是用户想要的）。
    /// </summary>
    public static MocapCameraInfo? PickPreferredCamera(IReadOnlyList<MocapCameraInfo> cameras)
    {
        if (cameras.Count == 0) return null;

        var preferred = cameras.FirstOrDefault(camera =>
            camera.Name.Contains("HD User Facing", StringComparison.OrdinalIgnoreCase));
        preferred ??= cameras.FirstOrDefault(camera =>
            camera.Name.Contains("Integrated", StringComparison.OrdinalIgnoreCase)
            || camera.Name.Contains("内置", StringComparison.Ordinal)
            || camera.Name.Contains("Face", StringComparison.OrdinalIgnoreCase));
        preferred ??= cameras.FirstOrDefault(camera => !IsVirtualCameraName(camera.Name));
        return preferred ?? cameras[0];
    }

    private static bool IsVirtualCameraName(string name)
        => name.Contains("DroidCam", StringComparison.OrdinalIgnoreCase)
           || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
           || name.Contains("OBS", StringComparison.OrdinalIgnoreCase)
           || name.Contains("ManyCam", StringComparison.OrdinalIgnoreCase)
           || name.Contains("Iriun", StringComparison.OrdinalIgnoreCase)
           || name.Contains("Phone", StringComparison.OrdinalIgnoreCase)
           || name.Contains("手机", StringComparison.Ordinal);

    /// <summary>平滑滑杆拖动时防抖（0.5 秒）再让会话重建数据源，避免每动一下就重启摄像头。</summary>
    private void ScheduleMocapApply()
    {
        if (_mocapApplyTimer is null)
        {
            _mocapApplyTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(500),
            };
            _mocapApplyTimer.Tick += OnMocapApplyTimerTick;
        }

        _mocapApplyTimer.Stop();
        _mocapApplyTimer.Start();
    }

    private void OnMocapApplyTimerTick(object? sender, EventArgs e)
    {
        _mocapApplyTimer?.Stop();
        Session.ApplyMocapSettings();
    }

    private void OnMocapStateChanged(object? sender, EventArgs e) => Ui(() =>
    {
        OnPropertyChanged(nameof(IsMocapRunning));
        OnPropertyChanged(nameof(MocapToggleText));
    });

    // ===================== 身体晃动测试 =====================

    /// <summary>晃动模式选项（配置里存中文名字符串，运行时按它选正弦组合）。</summary>
    public IReadOnlyList<OptionItem<string>> SwayModeOptions { get; } = OptionItem.From(
        ("左右摇", "左右摇（侧面看最明显）"),
        ("前后摇", "前后摇（前后点头感）"),
        ("扭腰", "扭腰（腰胯一起扭）"),
        ("椭圆", "椭圆（X/Z 相位差 90°）"),
        ("自然晃", "自然晃（多频叠加）"));

    /// <summary>当前晃动模式。</summary>
    public OptionItem<string>? SelectedSwayMode
    {
        get => _selectedSwayMode;
        set
        {
            if (!Set(ref _selectedSwayMode, value) || value is null) return;
            Cfg.BodySwayMode = value.Value;
            Session.ApplyRuntimeSettings();
            Log("身体晃动模式：" + value.Label);
        }
    }

    /// <summary>是否开启身体晃动测试（关掉后模型回静止）。</summary>
    public bool BodySwayEnabled
    {
        get => Cfg.BodySwayEnabled;
        set
        {
            if (Cfg.BodySwayEnabled == value) return;
            Cfg.BodySwayEnabled = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
            if (value) ReleaseHeadAutoPinForSway();
            StatusText = value ? "身体晃动已开启：模型会持续按设定模式摆动" : "身体晃动已关闭";
        }
    }

    /// <summary>晃动幅度（度）。</summary>
    public double BodySwayAmplitude
    {
        get => Math.Clamp(Cfg.BodySwayAmplitude, 0, 30);
        set
        {
            var clamped = Math.Clamp(value, 0, 30);
            if (Math.Abs(Cfg.BodySwayAmplitude - clamped) < 0.001) return;
            Cfg.BodySwayAmplitude = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>晃动速度（Hz）。</summary>
    public double BodySwaySpeed
    {
        get => Math.Clamp(Cfg.BodySwaySpeed, 0.1, 2);
        set
        {
            var clamped = Math.Clamp(value, 0.1, 2);
            if (Math.Abs(Cfg.BodySwaySpeed - clamped) < 0.001) return;
            Cfg.BodySwaySpeed = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>头部补偿（0 = 完全跟着晃，1 = 尽量保持朝前）。</summary>
    public double BodySwayHeadFollow
    {
        get => Math.Clamp(Cfg.BodySwayHeadFollow, 0, 1);
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(Cfg.BodySwayHeadFollow - clamped) < 0.001) return;
            Cfg.BodySwayHeadFollow = clamped;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>是否连腰部 / 腿部参数一起晃。</summary>
    public bool BodySwayIncludeHips
    {
        get => Cfg.BodySwayIncludeHips;
        set
        {
            if (Cfg.BodySwayIncludeHips == value) return;
            Cfg.BodySwayIncludeHips = value;
            OnPropertyChanged();
            Session.ApplyRuntimeSettings();
        }
    }

    /// <summary>关键参数实时值文本（100ms 刷新；看「身体晃 → AngleX → FrontHairX1」链条）。</summary>
    public string SwayValuesText
    {
        get => _swayValuesText;
        private set => Set(ref _swayValuesText, value);
    }

    /// <summary>「摇一摇」剩余时间文本。</summary>
    public string SwayDemoRemainingText
    {
        get => _swayDemoRemainingText;
        private set => Set(ref _swayDemoRemainingText, value);
    }

    /// <summary>页面 100ms 定时器调用：刷新晃动的实时值文本与「摇一摇」剩余时间。</summary>
    public void UpdateSwayDisplay(string valuesText, double demoRemainingSeconds)
    {
        if (!string.Equals(SwayValuesText, valuesText, StringComparison.Ordinal)) SwayValuesText = valuesText;
        SwayDemoRemainingText = demoRemainingSeconds > 0.05
            ? $"摇一摇演示中… 剩余 {demoRemainingSeconds:0.0} 秒"
            : "没在演示（点「摇一摇」演示 3 秒）";
    }

    /// <summary>摇一摇：打开晃动并让运行时演示 3 秒（不改幅度 / 速度，方便反复试）。</summary>
    public void ShakeSway()
    {
        if (!Cfg.BodySwayEnabled)
        {
            Cfg.BodySwayEnabled = true;
            OnPropertyChanged(nameof(BodySwayEnabled));
            Session.ApplyRuntimeSettings();
        }

        ReleaseHeadAutoPinForSway();
        Session.StartSwayDemo(3.0);
        StatusText = "摇一摇：3 秒演示中";
    }

    /// <summary>
    /// 开晃动前放开「拖动头部滑杆自动钉住」的那层固定参数（head 组）：前后摇 / 摇一摇会写
    /// ParamAngleX/Y/Z（含点头），不放开的话之前拖过的头部角度会把晃动的点头每帧盖掉，
    /// 表现就是「摇一摇头不动、前后摇没点头」。分组锁（faceHead）是用户明确勾的，不在这里动。
    /// </summary>
    private void ReleaseHeadAutoPinForSway()
    {
        var runtime = Runtime;
        if (runtime is null || !runtime.HasParameterOverrides("head")) return;
        runtime.ClearParameterOverrides("head");
        Log("身体晃动：已放开头部自动钉住（晃动期间头部交给晃动驱动；重新拖头部滑杆会再次钉住）");
    }

    /// <summary>停：停掉演示并关闭身体晃动。</summary>
    public void StopSway()
    {
        Session.StopSwayDemo();
        if (!Cfg.BodySwayEnabled) return;
        Cfg.BodySwayEnabled = false;
        OnPropertyChanged(nameof(BodySwayEnabled));
        Session.ApplyRuntimeSettings();
        StatusText = "已停止身体晃动";
    }

    // ===================== 面部测试（眼睛 / 嘴 / 舌头） =====================

    /// <summary>
    /// 眼睛组参数 Id（顺序即界面顺序）。
    /// 注意：眼珠 X / Y 在这个模型里是<b>左右眼共用</b>的一个参数（美术没绑左右独立的眼珠轴），
    /// 想左右眼分开调只能调「开闭 / 眯眼」这两个每组各一个的参数。
    /// </summary>
    private static readonly string[] FaceEyeIds =
    {
        "ParamEyeBallX", "ParamEyeBallY", "ParamEyeLOpen", "ParamEyeROpen",
        "LEyeSquint", "REyeSquint", "EyeSmile",
    };

    /// <summary>嘴组参数 Id。</summary>
    private static readonly string[] FaceMouthIds =
    {
        "ParamMouthOpenY", "ParamMouthForm", "JawOpen", "Mouthpucker", "MouthFunnel",
        "MouthPuckerWiden", "MouthPressLipOpen", "MouthRollUpper", "MouthRollLower",
        "MouthSmile_L", "MouthSmile_R", "PoutOffsetXL", "PoutOffsetXR",
    };

    /// <summary>舌头组参数 Id（重点：吐舌头）。</summary>
    private static readonly string[] FaceTongueIds =
    {
        "TongueOut", "ParamTongueUpDown", "ParamTongueWidth",
    };

    /// <summary>头部转动组参数 Id（左右转头 / 上下点头抬头 / 歪头）。</summary>
    private static readonly string[] FaceHeadIds =
    {
        "ParamAngleX", "ParamAngleY", "ParamAngleZ",
    };

    /// <summary>头部转动组的固定显示名（比 cdi3 的名字更直白：正负方向写清楚）。</summary>
    private static readonly (string Id, string Name)[] FaceHeadNames =
    {
        ("ParamAngleX", "头部左右转（负=朝左 / 正=朝右）"),
        ("ParamAngleY", "头部上下（负=低头 / 正=抬头）"),
        ("ParamAngleZ", "头部歪斜（负=左倾 / 正=右倾）"),
    };

    private readonly List<FaceParameterRowViewModel> _faceRows = new();
    private string _faceSummaryText = "模型加载后显示可调参数";

    /// <summary>眼睛组参数行。</summary>
    public ObservableCollection<FaceParameterRowViewModel> FaceEyeParameters { get; } = new();

    /// <summary>嘴组参数行。</summary>
    public ObservableCollection<FaceParameterRowViewModel> FaceMouthParameters { get; } = new();

    /// <summary>舌头组参数行。</summary>
    public ObservableCollection<FaceParameterRowViewModel> FaceTongueParameters { get; } = new();

    /// <summary>头部转动组参数行（左右转 / 上下 / 歪头）。</summary>
    public ObservableCollection<FaceParameterRowViewModel> FaceHeadParameters { get; } = new();

    /// <summary>面部参数统计文本（眼睛 / 嘴 / 舌头各几个）。</summary>
    public string FaceSummaryText
    {
        get => _faceSummaryText;
        private set => Set(ref _faceSummaryText, value);
    }

    private void BuildFaceParameters(ModelRuntime runtime)
    {
        ClearFaceParameters();
        try
        {
            var model = runtime.Model;
            var display = runtime.Display;

            void Add(ObservableCollection<FaceParameterRowViewModel> target, string id, string? displayName = null)
            {
                var parameter = model.FindParameter(id);
                if (parameter is null) return;

                string? name = displayName;
                if (name is null && display is not null && display.ParameterNames.TryGetValue(id, out var foundName))
                {
                    name = foundName;
                }

                var row = new FaceParameterRowViewModel(parameter, name);
                SubscribeModuleRow("face", row);
                target.Add(row);
                _faceRows.Add(row);
            }

            foreach (var id in FaceEyeIds) Add(FaceEyeParameters, id);
            foreach (var id in FaceMouthIds) Add(FaceMouthParameters, id);
            foreach (var id in FaceTongueIds) Add(FaceTongueParameters, id);
            foreach (var (id, name) in FaceHeadNames) Add(FaceHeadParameters, id, name);

            FaceSummaryText = $"{_faceRows.Count} 个可调参数（头部 {FaceHeadParameters.Count} / " +
                              $"眼睛 {FaceEyeParameters.Count} / 嘴 {FaceMouthParameters.Count} / 舌头 {FaceTongueParameters.Count}）";
        }
        catch (Exception ex)
        {
            FaceSummaryText = "面部参数读取失败：" + ex.Message;
        }
    }

    private void ClearFaceParameters()
    {
        FaceEyeParameters.Clear();
        FaceMouthParameters.Clear();
        FaceTongueParameters.Clear();
        FaceHeadParameters.Clear();
        _faceRows.Clear();
        FaceSummaryText = "模型加载后显示可调参数";
    }

    /// <summary>
    /// 页面 100ms 定时器调用：把滑杆 / 当前值刷新成模型真实值
    /// （动捕 / 眼睛跟随 / 表情可能在每帧写这些参数，界面上要能看到实际值）。
    /// </summary>
    public void RefreshFaceValues()
    {
        foreach (var row in _faceRows) row.RefreshFromModel();
    }

    /// <summary>应用「面部测试」预设（按钮命令 / 截图调试钩子共用）。</summary>
    /// <param name="preset">tongue / open / pucker / smile / wink / rolleyes / reset。</param>
    public void ApplyFacePreset(string preset)
    {
        if (Runtime?.IsLoaded != true)
        {
            StatusText = "模型还没加载，无法应用面部预设";
            return;
        }

        var applied = new List<string>();
        void Set(string id, double value) => SetFaceValue(id, value, applied);

        switch (preset)
        {
            case "open":
                Set("ParamMouthOpenY", 1);
                Set("JawOpen", 1);
                break;

            case "pucker":
                Set("Mouthpucker", 1);
                Set("ParamMouthForm", 0.3);
                break;

            case "smile":
                Set("MouthSmile_L", 1);
                Set("MouthSmile_R", 1);
                Set("EyeSmile", 1);
                Set("ParamMouthForm", 1);
                break;

            case "wink":
                Set("ParamEyeLOpen", 0.05);
                Set("ParamEyeROpen", 1);
                break;

            case "rolleyes":
                // 眼珠 Y 运行时上限扩展后，2.4 才能明显把黑眼珠翻到上眼睑附近。
                Set("ParamEyeBallY", 2.4);
                Set("ParamEyeLOpen", 0.55);
                Set("ParamEyeROpen", 0.55);
                break;

            // 头部转动预设（超出模型范围会自动夹到参数 min/max）：
            case "headup":
                Set("ParamAngleY", 30);
                Set("ParamAngleX", 0);
                break;

            case "headdown":
                Set("ParamAngleY", -30);
                Set("ParamAngleX", 0);
                break;

            case "headleft":
                Set("ParamAngleX", -30);
                Set("ParamAngleY", 0);
                break;

            case "headright":
                Set("ParamAngleX", 30);
                Set("ParamAngleY", 0);
                break;

            case "headtilt":
                Set("ParamAngleZ", 30);
                break;

            case "reset":
                FaceHeadOverrideEnabled = false;
                FaceEyeOverrideEnabled = false;
                FaceMouthOverrideEnabled = false;
                FaceTongueOverrideEnabled = false;   // 恢复默认 = 四个分组锁全部解除，参数交还给动作 / 待机系统
                foreach (var row in _faceRows) row.SetValue((float)row.DefaultValue);
                break;

            default:   // tongue（默认）
                preset = "tongue";
                Set("TongueOut", 1);
                Set("ParamMouthOpenY", 0.7);
                Set("JawOpen", 0.4);
                Set("ParamMouthForm", 0.5);
                break;
        }

        RefreshFaceValues();
        var summary = preset == "reset"
            ? "面部测试：已恢复全部面部参数默认值"
            : $"面部测试：预设「{FacePresetDisplayName(preset)}」→ " + string.Join("，", applied);
        Log(summary);
        StatusText = summary;
    }

    private void SetFaceValue(string id, double value, List<string> applied)
    {
        try
        {
            var row = _faceRows.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
            if (row is not null)
            {
                row.SetValue((float)Math.Clamp(value, row.Minimum, row.Maximum));
                applied.Add($"{id}={row.Value:0.00}");
                return;
            }

            var parameter = Runtime?.Model.FindParameter(id);
            if (parameter is null) return;
            parameter.Value = (float)value;
            applied.Add($"{id}={parameter.Value:0.00}");
        }
        catch
        {
            // 单个参数失败不影响其它预设值
        }
    }

    /// <summary>预设中文名（日志 / 界面提示用）。</summary>
    public static string FacePresetDisplayName(string preset) => preset switch
    {
        "open" => "😲 张嘴",
        "pucker" => "😗 撅嘴",
        "smile" => "😊 微笑",
        "wink" => "😉 眨眼",
        "rolleyes" => "🙄 翻白眼",
        "headup" => "🧭 抬头",
        "headdown" => "🧭 低头",
        "headleft" => "🧭 转头朝左",
        "headright" => "🧭 转头朝右",
        "headtilt" => "🧭 歪头",
        "reset" => "😐 重置面部",
        _ => "😛 吐舌头",
    };

}
