using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CoreAi = YuLiangToolkit.Core.AI;
using YuLiangToolkit.Tools.Live2D.Ai;
using YuLiangToolkit.Tools.Live2D.Audio;
using YuLiangToolkit.Tools.Live2D.Play;
using YuLiangToolkit.Tools.Live2D.Interop;
using YuLiangToolkit.Tools.Live2D.Mocap;
using YuLiangToolkit.Tools.Live2D.Model;
using YuLiangToolkit.Tools.Live2D.Rendering;
using YuLiangToolkit.Tools.Live2D.Speech;
using YuLiangToolkit.Tools.Live2D.ViewModels;
using YuLiangToolkit.Tools.Live2D.Views;

namespace YuLiangToolkit.Tools.Live2D;

/// <summary>
/// 页面 / 桌宠共用的一帧渲染目标：会话每帧先 <see cref="ModelRuntime.Tick"/> 一次，再依次叫它们各自出图。
///
/// <para>为什么要有这个接口：工具页和桌宠**同时可见**时都要拿到自己尺寸的画面。
/// 如果两边都往同一个 <c>renderer.Bitmap</c> 画，位图尺寸会被对方改来改去（还互相覆盖内容）。
/// 所以会话只 Tick 一次（动作速度才不会翻倍），两个目标各自用自己的 <see cref="CubismRenderer"/>
/// （共享同一份只读纹理）分别渲染。</para>
/// </summary>
public interface ILive2DFrameTarget
{
    /// <summary>这个目标现在值不值得渲染（页面切走 / 窗口最小化时返回 false，省 CPU）。</summary>
    bool IsTargetVisible { get; }

    /// <summary>用运行时当前这一帧画自己的位图（在 UI 线程、<see cref="ModelRuntime.Tick"/> 之后调用）。</summary>
    void RenderFrame(ModelRuntime runtime);
}

/// <summary>
/// 「Live2D 桌宠」的后台会话（整个进程一个）：管理模型运行时、唯一的帧循环、工具页与桌宠窗口的存活。
///
/// <para>与 KPS 的 Overlay 同一套思路：模型加载慢（5 张 4096 纹理）、桌宠窗口要在切到别的工具页之后
/// 继续显示，所以它们放在会话里；工具页只是「控制面板」，页面关掉时若桌宠还开着，会话继续跑。</para>
///
/// <para><b>帧循环</b>：会话持有一个 <see cref="DispatcherTimer"/>：每帧 = Tick 一次 → 页面目标渲染 → 桌宠目标渲染。
/// 页面和桌宠同时可见时桌宠降到约 15fps（页面仍按 <see cref="Live2DConfig.FpsLimit"/>），避免两张大图
/// 一起抢 UI 线程。页面切走 / 窗口最小化且桌宠也没开时定时器停下；两边都关掉后再过一会儿释放模型内存。</para>
///
/// <para><b>线程</b>：公开方法都应在 UI 线程调用；模型加载在后台线程（<see cref="Task.Run(Action)"/>），
/// 加载完成 / 失败都切回 UI 线程再改界面状态。开发调试截图模式（环境变量 <c>YLT_SHOT</c> /
/// <c>YLT_LIVE2D_SHOT_PET</c>）下改成 UI 线程同步加载，保证外壳 1200ms 后截图时画面已经出来。</para>
/// </summary>
public sealed partial class Live2DSession
{
    /// <summary>全局唯一会话。</summary>
    public static Live2DSession Current { get; } = new();

    /// <summary>两边都没人看着时，模型保留多久再释放内存（毫秒）。</summary>
    private const int IdleUnloadDelayMs = 45_000;

    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private Live2DViewModel? _viewModel;
    private ModelRuntime? _runtime;
    private CubismRenderer? _petRenderer;
    private PetWindow? _pet;
    private ILive2DFrameTarget? _pageTarget;

    private DispatcherTimer? _frameTimer;
    private DispatcherTimer? _idleUnloadTimer;
    private TimeSpan _lastFrameTime;
    private long _frameIndex;

    private Task? _loadTask;
    private CancellationTokenSource? _loadCts;
    private double _lastReportedProgress = -1;
    private bool _loading;
    private double _loadProgress;
    private string? _loadError;
    private double _lastLoadMilliseconds;

    private bool _pageActive;
    private bool _initialized;
    private bool _shutdown;
    private bool _windowCloseHooked;
    private bool _frameErrorLogged;

    private DateTime _lastPageEyeTime = DateTime.MinValue;

    // 帧耗时测量：页面 / 桌宠各自上一帧的渲染毫秒数（页面与桌宠同开太吃力时给桌宠降频）
    private double _lastPageRenderMs;
    private double _lastPetRenderMs;
    private bool _dualSlowLogged;

    // 只有桌宠可见、渲染太吃力时自动降一半帧率（一次性日志说明，不重复刷）
    private bool _petOnlySlowLogged;

    // ===== 摄像头面部动捕（数据源生命周期归会话管：页面 / 桌宠可见才开，隐私 + 省 CPU） =====
    private readonly SemaphoreSlim _mocapGate = new(1, 1);
    private MocapCameraSource? _mocap;
    private MocapSettings? _mocapAppliedSettings;
    private string? _mocapStartError;
    private string? _lastLoggedMocapError;
    private int _mocapRevision;
    private bool _mocapSelfTestStarted;

    // ===== 身体晃动演示钩子（YLT_LIVE2D_SWAY_DEMO） =====
    private bool _swayDemoApplied;

    // ===== 面部测试 / 鼠标跟随演示钩子（YLT_LIVE2D_FACE_DEMO / YLT_LIVE2D_EYE_DEMO，截图验收用） =====
    private bool _faceDemoApplied;
    private bool _eyeDemoApplied;

    // ===== 音乐跟唱 · 律动（WASAPI 回环采集系统正在播放的声音；不申请麦克风、不录音、不保存） =====
    private readonly SemaphoreSlim _musicGate = new(1, 1);
    private MusicReactiveSource? _music;
    private string? _musicStartError;
    private string? _lastLoggedMusicError;
    private int _musicRevision;
    private bool _musicSelfTestStarted;

    // ===== 全身轻晃（以脚为支点渲染层倾斜）演示钩子 =====
    private bool _bodyLeanDemoApplied;

    // ===== 动作演示（手势 / 表演 / 舞蹈）与说话 / 聊天气泡（Windows 自带 TTS） =====
    private TtsService? _tts;    private SpeechBubbleWindow? _bubble;
    private CancellationTokenSource? _bubbleHideCts;
    private string? _lastLoggedSpeechError;
    private string? _lastSilentBubbleText;
    private TimeSpan _idleChatterNextAt = TimeSpan.MinValue;
    private bool _speechSelfTestStarted;
    private bool _actionDemoApplied;
    private bool _bubbleShotApplied;
    private string? _bubbleShotPath;

    // ===== 桌宠鼠标互动（热区事件 → 软妹台词语音，1.5 秒节流） =====

    /// <summary>点击 / 抚摸产生的临时表情（前倾 / 爱心眼 / 脸红等）保持秒数。</summary>
    private const double InteractionExpressionHoldSeconds = 3.0;

    private bool _interactionDemoApplied;
    private TimeSpan _lastInteractionVoiceAt = TimeSpan.MinValue;
    private TimeSpan _lastInteractionVisualAt = TimeSpan.MinValue;
    private TimeSpan _lastObservationAt = TimeSpan.MinValue;
    private string? _lastObservationLine;
    private bool _observationDemoApplied;
    private TimeSpan _lastTailWagAt = TimeSpan.MinValue;
    private bool _tailWagDemoApplied;
    private bool _pokeDemoApplied;
    private TimeSpan _pokeReactionAt = TimeSpan.MinValue;
    private bool _pokeReactionTriggered;
    private bool _pokeReactionVisualApplied;
    private bool _pokeReactionSpeechDone;
    private string? _lastChestLine;
    private TimeSpan _lastChestReactionAt = TimeSpan.MinValue;
    private string? _lastInteractionVoiceLine;
    private string? _lastInteractionVoiceEvent;

    // ===== AI 聊天 · 好感度（DeepSeek；聊天窗 + 语音 / 气泡 / 表情 / 动作联动 + 主动说话调度） =====
    private AiChatService? _aiChat;
    private AiChatWindow? _aiChatWindow;
    private DispatcherTimer? _aiTickTimer;
    private bool _aiChatShotApplied;
    private string? _aiChatShotPath;
    private TimeSpan _aiExpressionClearAt = TimeSpan.MinValue;
    private readonly Random _aiMoodRandom = new();
    private string? _lastAiError;

    // ===== 养成：饱食度 / 金币 / 每日任务 / 投喂（饭团物理层 + 吃饭动作） =====
    private PetCareService? _care;
    private PetFoodWindow? _foodWindow;
    private TimeSpan _nextHungryReminderAt = TimeSpan.MinValue;
    private bool _hungryReminderScheduled;
    private string? _lastCareNotice;
    private TimeSpan _lastFeedTraceAt = TimeSpan.MinValue;
    private bool _feedShotApplied;
    private long _lastInteractionEventCount;
    private bool _ttsAuditionApplied;

    private Live2DSession()
    {
    }

    // ===================== 对外状态 =====================

    /// <summary>工具页 ViewModel（没创建过为 null）。</summary>
    public Live2DViewModel? ViewModel => _viewModel;

    /// <summary>当前模型运行时（没加载 / 已释放为 null）。</summary>
    public ModelRuntime? Runtime => _runtime;

    /// <summary>桌宠专用的渲染器（与页面渲染器共享纹理；没加载 / 创建失败为 null）。</summary>
    public CubismRenderer? PetRenderer => _petRenderer;

    /// <summary>模型是否加载完成且可用。</summary>
    public bool IsLoaded => _runtime?.IsLoaded == true;

    /// <summary>是否正在加载模型。</summary>
    public bool IsLoading => _loading;

    /// <summary>加载进度 0~1。</summary>
    public double LoadProgress => _loadProgress;

    /// <summary>加载失败原因（成功为 null）。</summary>
    public string? LoadError => _loadError;

    /// <summary>最近一次加载耗时（毫秒，给界面的信息卡显示）。</summary>
    public double LastLoadMilliseconds => _lastLoadMilliseconds;

    /// <summary>工具页当前是否在前台（页面打开着）。</summary>
    public bool IsPageActive => _pageActive;

    /// <summary>桌宠窗口当前是否显示着。</summary>
    public bool IsPetVisible => _pet is not null;

    /// <summary>
    /// 是不是「开发调试截图模式」（设置了 <c>YLT_SHOT</c> 或 <c>YLT_LIVE2D_SHOT_PET</c>）：
    /// 这种模式下模型在 UI 线程同步加载、纹理固定 2048，保证外壳 1200ms 后截图时画面已经出来。
    /// </summary>
    public bool IsDebugShotMode =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YLT_SHOT"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YLT_LIVE2D_SHOT_PET"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("YLT_LIVE2D_SHOT_CHAT"));

    /// <summary>桌宠截图钩子路径（环境变量 <c>YLT_LIVE2D_SHOT_PET</c>；没设置为空串）。</summary>
    public string PetDebugShotPath =>
        Environment.GetEnvironmentVariable("YLT_LIVE2D_SHOT_PET")?.Trim() ?? "";

    /// <summary>
    /// 画布宽高比（宽 / 高）。模型没加载时用内置模型的 3749 / 7697，保证桌宠窗口先有个合理的长宽比。
    /// </summary>
    public double CanvasAspect
    {
        get
        {
            var model = _runtime?.Model;
            try
            {
                if (model is not null && model.CanvasWidthPixels > 0 && model.CanvasHeightPixels > 0)
                    return model.CanvasWidthPixels / model.CanvasHeightPixels;
            }
            catch { /* 运行时没准备好时用默认比例 */ }
            return 3749.0 / 7697.0;
        }
    }

    /// <summary>加载状态 / 模型 / 桌宠显隐变化时触发（在 UI 线程）。</summary>
    public event EventHandler? StateChanged;

    /// <summary>桌宠显示 / 隐藏时触发（在 UI 线程）。</summary>
    public event EventHandler? PetVisibilityChanged;

    // ===================== 动捕 / 身体晃动 对外状态 =====================

    /// <summary>当前动捕数据源（没创建为 null；UI 读 <c>Latest</c> / <c>LatestPreview</c> / <c>MeasuredFps</c>）。</summary>
    public MocapCameraSource? MocapSource => _mocap;

    /// <summary>动捕最近一次启动错误（空 = 没错误）。</summary>
    public string MocapStartError => _mocapStartError ?? "";

    /// <summary>动捕数据源是否正在采集。</summary>
    public bool IsMocapRunning => _mocap?.IsRunning == true;

    /// <summary>动捕数据源状态变化时触发（启动 / 停止 / 出错；可能在后台线程）。</summary>
    public event EventHandler? MocapStateChanged;

    /// <summary>身体晃动演示（「摇一摇」）还剩多少秒（0 = 没在演示）。</summary>
    public double SwayDemoRemainingSeconds
    {
        get
        {
            try { return _runtime?.SwayDemoRemainingSeconds ?? 0; } catch { return 0; }
        }
    }

    /// <summary>页面或桌宠现在是否有人看着（决定要不要开摄像头）。</summary>
    private bool IsPageOrPetVisible => _pageTarget is { IsTargetVisible: true } || _pet?.IsVisible == true;

    // ===================== 音乐跟唱 · 律动 对外状态 =====================

    /// <summary>当前音乐回环数据源（没启用为 null；UI 读 <c>Latest</c> / SMTC 媒体信息）。</summary>
    public MusicReactiveSource? MusicSource => _music;

    /// <summary>音乐采集最近一次启动错误（空 = 没错误）。</summary>
    public string MusicStartError => _musicStartError ?? "";

    /// <summary>音乐回环采集是否正在运行。</summary>
    public bool IsMusicRunning => _music?.IsRunning == true;

    /// <summary>音乐采集状态变化时触发（启动 / 停止 / 出错 / 换歌；可能在后台线程）。</summary>
    public event EventHandler? MusicStateChanged;

    // ===================== 说话 / 轻对话 对外状态（Windows 自带 TTS） =====================

    /// <summary>现在是否在说话（帧循环会把它同步给 <c>runtime.SpeechActive</c>）。</summary>
    public bool IsSpeaking => _tts?.IsSpeaking == true;

    /// <summary>说话时的嘴型开合（0~1，随播放进度；帧循环同步给 <c>runtime.SpeechMouthOpen</c>）。</summary>
    public double SpeechMouthOpen
    {
        get
        {
            try { return _tts?.MouthOpen ?? 0; }
            catch { return 0; }
        }
    }

    /// <summary>语音最近一次错误（空 = 没错误）。</summary>
    public string SpeechLastError => _tts?.LastError ?? "";

    /// <summary>最近一次说的话（含语音关闭时的纯气泡文字；空 = 还没说过）。</summary>
    public string LastSpokenText => !string.IsNullOrWhiteSpace(_lastSilentBubbleText)
        ? _lastSilentBubbleText
        : _tts?.LastSpokenText ?? "";

    /// <summary>语音状态变化（开始 / 结束 / 出错；在 UI 线程触发）。</summary>
    public event EventHandler? SpeechStateChanged;

    // ===================== AI 聊天 · 好感度 对外状态（DeepSeek） =====================

    /// <summary>AI 聊天服务（没创建过为 null；聊天窗 / 测试页 AI 设置卡共用）。</summary>
    public AiChatService? AiChat => _aiChat;

    /// <summary>聊天窗当前是否显示着。</summary>
    public bool IsAiChatWindowVisible => _aiChatWindow is { IsChatVisible: true };

    /// <summary>今天累计消耗的 token（估成本用；界面显示）。</summary>
    public long AiTodayTokens => _aiChat?.TodayTokens ?? 0;

    /// <summary>AI 聊天的一句话状态（设置卡 / 聊天窗底部显示）。</summary>
    public string AiStatusSummaryText
    {
        get
        {
            var cfg = _viewModel?.Cfg;
            if (cfg is null) return "AI 聊天：未初始化";
            var online = !string.IsNullOrWhiteSpace(GetAiApiKey());
            var thinking = AiThinkingLevels.ToConfig(AiThinkingLevels.FromConfig(cfg.AiThinkingLevel));
            var value = _aiChat?.Affection.Value ?? 50;
            var mood = _aiChat?.Affection.MoodText ?? "平常";
            return $"{(online ? "DeepSeek 在线" : "离线兜底（未填 API Key）")} · {cfg.AiModel} · 思考{thinking} · " +
                   $"好感度 {value:0.0}（{mood}）";
        }
    }

    /// <summary>AI 聊天状态变化（配置 / 好感度 / 忙碌状态；在 UI 线程触发）。</summary>
    public event EventHandler? AiChatStateChanged;

    /// <summary>打开聊天窗（没建就建；桌宠可见时贴桌宠下方 / 左侧跟随）。</summary>
    public void ShowAiChatWindow()
    {
        if (_shutdown) return;
        EnsureInitialized();
        HookWindowClose();

        var vm = EnsureViewModel();
        var chat = EnsureAiChat();

        if (_aiChatWindow is { IsChatVisible: true })
        {
            UpdateAiChatWindowPosition();
            return;
        }

        try
        {
            if (_aiChatWindow is null)
            {
                var window = new AiChatWindow(chat, vm.Cfg, EnsureCare(), SpawnRiceBall,
                    onConfigChanged: OnAiChatWindowConfigChanged,
                    openSettings: OpenToolPageFromPet);
                window.Closed += OnAiChatWindowClosed;
                window.FollowToggled += OnAiChatWindowFollowToggled;
                _aiChatWindow = window;
            }

            _aiChatWindow.ShowChat();
            _aiChatWindow.ApplySavedPositionIfManual();
            UpdateAiChatWindowPosition();
            TryApplyAiChatDebugPosition();
            vm.Cfg.AiChatWindowOpen = true;
            SaveConfigNow();
            UpdateAiTickTimer();
            _viewModel?.Log("AI 聊天窗已打开（在桌宠下方 / 旁边，跟着桌宠走）");
        }
        catch (Exception ex)
        {
            _aiChatWindow = null;
            _viewModel?.Log("打开 AI 聊天窗失败：" + ex.Message);
        }

        RaiseAiChatStateChanged();
    }

    /// <summary>隐藏聊天窗（不销毁，下次打开很快）。</summary>
    public void HideAiChatWindow()
    {
        if (_aiChatWindow is not null)
        {
            try { _aiChatWindow.HideChat(); } catch { /* 忽略 */ }
        }
        if (_viewModel is not null) _viewModel.Cfg.AiChatWindowOpen = false;
        SaveConfigNow();
        UpdateAiTickTimer();
        RaiseAiChatStateChanged();
    }

    /// <summary>显示 / 隐藏聊天窗。</summary>
    public void ToggleAiChatWindow()
    {
        if (IsAiChatWindowVisible) HideAiChatWindow();
        else ShowAiChatWindow();
    }

    /// <summary>
    /// 把配置里的 AI 设置（请求参数 / 人格 / 好感度规则 / 主动聊天）推给聊天服务。
    /// 设置卡上的滑杆 / 下拉改一下就应该调它（内部会重读配置并落盘）。
    /// </summary>
    public void ApplyAiSettings()
    {
        if (_shutdown) return;
        try
        {
            EnsureAiChat().ApplySettings();
        }
        catch (Exception ex)
        {
            _viewModel?.Log("应用 AI 设置失败：" + ex.Message);
        }
        UpdateAiTickTimer();
        RaiseAiChatStateChanged();
    }

    /// <summary>设置 DeepSeek API Key（空白 = 清除；落盘走 DPAPI 密文）。全局 AI 已启用时写入全局设置。</summary>
    public void SetAiApiKey(string? plainKey)
    {
        var vm = EnsureViewModel();
        var plain = (plainKey ?? "").Trim();
        if (CoreAi.AiRuntime.Config.Enabled)
        {
            CoreAi.AiRuntime.Config.ApiKeyProtected = plain.Length == 0 ? "" : CoreAi.AiKeyProtector.Protect(plain);
            CoreAi.AiRuntime.Save();
        }
        else
        {
            vm.Cfg.AiApiKeyProtected = plain.Length == 0 ? "" : AiSecretStore.Protect(plain);
            SaveConfigNow();
        }
        if (_aiChat is not null)
        {
            _aiChat.ApplySettings();
            // 让界面上的「在线 / 离线」立刻刷新
            _aiChat.OnPropertyChanged(nameof(AiChatService.HasUsableApiKey));
        }
        vm.Log(plain.Length == 0 ? "已清除 DeepSeek API Key（聊天用离线兜底）" : "已保存 DeepSeek API Key（本机 DPAPI 加密）");
        RaiseAiChatStateChanged();
    }

    /// <summary>
    /// 取回明文 API Key：优先用「主页设置 → AI 设置」里的全局 Key；全局没填时兼容旧版
    /// Live2D 自己的配置（老用户升级不丢 Key）。总开关 / 本工具开关关着时返回空串 = AI 不可用。
    /// </summary>
    public string GetAiApiKey()
    {
        try
        {
            if (!CoreAi.AiRuntime.IsToolEnabled("live2d")) return "";
            var global = CoreAi.AiRuntime.GetApiKey();
            if (!string.IsNullOrWhiteSpace(global)) return global;
            return AiSecretStore.Unprotect(_viewModel?.Cfg.AiApiKeyProtected);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>手动设置好感度（用户自己拖，不走自然模式规则）。</summary>
    public void SetAiAffection(double value)
    {
        var chat = EnsureAiChat();
        chat.SetAffection(value);
        SaveConfigNow();
        RaiseAiChatStateChanged();
    }

    /// <summary>好感度重置为 50（默认初始值）。</summary>
    public void ResetAiAffection()
    {
        SetAiAffection(50);
        _viewModel?.Log("好感度已重置为 50");
    }

    /// <summary>清空聊天记录（好感度不动）。</summary>
    public void ClearAiConversation()
    {
        try
        {
            EnsureAiChat().ClearConversation();
            _viewModel?.Log("AI 聊天记录已清空");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("清空 AI 聊天记录失败：" + ex.Message);
        }
        RaiseAiChatStateChanged();
    }

    /// <summary>测试 API 连通性（设置卡「测试连接」按钮）。</summary>
    public async Task<AiConnectionTestResult> TestAiConnectionAsync()
    {
        try
        {
            var result = await EnsureAiChat().TestConnectionAsync();
            _viewModel?.Log("AI 连接测试：" + result.Message);
            return result;
        }
        catch (Exception ex)
        {
            var message = "测试连接失败：" + ex.Message;
            _viewModel?.Log(message);
            return new AiConnectionTestResult { Ok = false, Message = message };
        }
    }

    // ===================== 养成：饱食度 · 金币 · 每日任务 · 投喂 =====================

    /// <summary>养成服务（饱食度 / 金币 / 饭团库存 / 每日任务；第一次访问懒创建）。</summary>
    public PetCareService Care => EnsureCare();

    /// <summary>投喂层现在有没有饭团。</summary>
    public bool IsFoodLayerVisible => _foodWindow?.HasBalls == true;

    /// <summary>
    /// 把配置里的养成设置推给服务（自然模式 / 锁定 / 掉值速度 / 任务开关 / 饥饿提醒）。
    /// 设置卡改滑杆 / 勾选框后调它。
    /// </summary>
    public void ApplyCareSettings()
    {
        if (_shutdown) return;
        try
        {
            EnsureCare().ApplySettings();
        }
        catch (Exception ex)
        {
            _viewModel?.Log("应用养成设置失败：" + ex.Message);
        }
        try { _aiChatWindow?.RefreshCareHud(); } catch { /* 聊天窗没开：忽略 */ }
        UpdateAiTickTimer();
    }

    /// <summary>花金币买一个饭团（只买不扔；库存 +1）。金币不足 / 锁定 / 总开关关闭返回 false。</summary>
    public bool BuyRiceBall(RiceBallKind kind)
    {
        if (_shutdown) return false;
        var vm = EnsureViewModel();
        if (!vm.Cfg.PetCareEnabled)
        {
            ShowCareToast("养成系统已关闭（到「饥饿 · 金币 · 每日任务」卡里打开）", CareNoticeKind.Warning);
            return false;
        }

        var care = EnsureCare();
        if (!care.TryBuy(kind, out var error))
        {
            ShowCareToast(error, CareNoticeKind.Warning);
            return false;
        }

        _viewModel?.Log($"买了一个{RiceBallCatalog.Get(kind).Name}（剩 {care.Coins} 金币，库存 {care.GetInventory(kind)}）");
        RaiseAiChatStateChanged();
        return true;
    }

    /// <summary>
    /// 弄一个饭团丢到屏幕上（有库存就用库存，没有就自动买一个）。
    /// 桌宠没显示会自动显示；调用后由投喂层负责物理 / 拖拽 / 进嘴判定。
    /// </summary>
    public bool SpawnRiceBall(RiceBallKind kind)
    {
        if (_shutdown) return false;
        var vm = EnsureViewModel();
        if (!vm.Cfg.PetCareEnabled)
        {
            ShowCareToast("养成系统已关闭（到「饥饿 · 金币 · 每日任务」卡里打开）", CareNoticeKind.Warning);
            return false;
        }

        EnsureInitialized();
        HookWindowClose();
        var care = EnsureCare();

        // 先出库；没库存就买一个再出库
        string error;
        if (care.GetInventory(kind) > 0)
        {
            if (!care.TryConsumeInventory(kind, out error))
            {
                ShowCareToast(error, CareNoticeKind.Warning);
                return false;
            }
        }
        else
        {
            if (!care.TryBuy(kind, out error))
            {
                ShowCareToast(error, CareNoticeKind.Warning);
                return false;
            }
            if (!care.TryConsumeInventory(kind, out error))
            {
                ShowCareToast(error, CareNoticeKind.Warning);
                return false;
            }
        }

        try
        {
            if (!IsPetVisible) ShowPet();
            var window = EnsureFoodWindow();
            window.SpawnRiceBall(kind, ComputeFoodSpawnPoint());
            vm.Log($"丢出一个{RiceBallCatalog.Get(kind).Name}：拖住它甩给大肥鱼，掉进嘴里才算吃掉");
            RaiseAiChatStateChanged();
            return true;
        }
        catch (Exception ex)
        {
            _viewModel?.Log("丢饭团失败：" + ex.Message);
            ShowCareToast("丢饭团失败：" + ex.Message, CareNoticeKind.Warning);
            return false;
        }
    }

    /// <summary>清掉投喂层上的所有饭团（隐藏桌宠 / 退出时用）。</summary>
    public void ClearFoodLayer()
    {
        try { _foodWindow?.DisposeBalls(); } catch { /* 忽略 */ }
        try { _runtime?.ClearFeedFocus(); } catch { /* 忽略 */ }
    }

}
