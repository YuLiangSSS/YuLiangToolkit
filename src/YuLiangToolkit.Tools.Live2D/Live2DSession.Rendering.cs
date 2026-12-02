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

public sealed partial class Live2DSession
{
    public void ApplyRuntimeSettings()
    {
        var runtime = _runtime;
        var cfg = _viewModel?.Cfg;
        if (runtime is null || cfg is null) return;

        try
        {
            runtime.PhysicsEnabled = cfg.PhysicsEnabled;
            runtime.PhysicsStrength = Math.Clamp(cfg.PhysicsStrength, 0, 1);
            runtime.IdleEnabled = cfg.IdleEnabled;
            runtime.AutoBlink = cfg.AutoBlink;
            runtime.EyeTrackingEnabled = cfg.EyeTracking;
        runtime.EyeTrackingPauseOnAction = cfg.EyeTrackingPauseOnAction;
            runtime.EyeTrackingSmoothing = Math.Clamp(cfg.EyeTrackingSmoothing, 0.05, 1);
            runtime.EyeTrackingHeadStrength = Math.Clamp(cfg.EyeTrackingHeadStrength, 0.2, 1.5);
            runtime.EyeTrackingEyeStrength = Math.Clamp(cfg.EyeTrackingEyeStrength, 0.2, 1.5);
            runtime.EyeTrackingBodyStrength = Math.Clamp(cfg.EyeTrackingBodyStrength, 0, 1.5);

            // 鼠标跟随灵敏度：横向 / 抬头 / 低头 / 纵向偏移（桌宠全局鼠标也共用这套）
            runtime.EyeTrackingHorizontalGain = Math.Clamp(cfg.EyeTrackingHorizontalGain, 0.3, 3);
            runtime.EyeTrackingUpGain = Math.Clamp(cfg.EyeTrackingUpGain, 0.3, 3);
            runtime.EyeTrackingDownGain = Math.Clamp(cfg.EyeTrackingDownGain, 0.3, 3);
            runtime.EyeTrackingVerticalOffset = Math.Clamp(cfg.EyeTrackingVerticalOffset, -0.5, 0.5);

            runtime.IdleMotion = FindIdleMotion(runtime, cfg.IdleMotion);

            // 摄像头面部动捕：驱动开关与强度（数据源本身由 ApplyMocapSettings 启停 / 重建）
            runtime.MocapEnabled = cfg.MocapEnabled;
            runtime.MocapHeadEnabled = cfg.MocapHeadEnabled;
            runtime.MocapBlinkEnabled = cfg.MocapBlinkEnabled;
            runtime.MocapMouthEnabled = cfg.MocapMouthEnabled;
            runtime.MocapHeadStrength = Math.Clamp(cfg.MocapHeadStrength, 0, 1.5);
            runtime.MocapEyeStrength = Math.Clamp(cfg.MocapEyeStrength, 0, 1.5);
            runtime.MocapMouthStrength = Math.Clamp(cfg.MocapMouthStrength, 0, 1.5);

            // 身体晃动测试（参数由运行时 BodySwayController 每帧写；「摇一摇」是临时演示）
            runtime.SwayEnabled = cfg.BodySwayEnabled;
            runtime.SwayMode = cfg.BodySwayMode;
            runtime.SwayAmplitudeDegrees = Math.Clamp(cfg.BodySwayAmplitude, 0, 30);
            runtime.SwaySpeedHz = Math.Clamp(cfg.BodySwaySpeed, 0.1, 2);
            runtime.SwayHeadFollow = Math.Clamp(cfg.BodySwayHeadFollow, 0, 1);
            runtime.SwayIncludeHips = cfg.BodySwayIncludeHips;

            // 音乐跟唱 / 律动（数据源本身由 ApplyMusicSettings 启停；这里只推驱动参数）
            runtime.MusicEnabled = cfg.MusicReactiveEnabled;
            runtime.MusicMode = MapMusicMode(cfg.MusicReactiveMode);
            runtime.MusicLipSyncStrength = Math.Clamp(cfg.MusicLipSyncStrength, 0, 1.5);
            runtime.MusicSwayStrength = Math.Clamp(cfg.MusicSwayStrength, 0, 1.5);
            runtime.MusicSwayEnabled = cfg.MusicSwayEnabled;
            runtime.MusicHeadBobEnabled = cfg.MusicHeadBobEnabled;

            // 全身轻晃：以脚为支点的整身轻倾（运行时算角度，UI 渲染层按它旋转；不是扭腰）
            runtime.BodyLeanEnabled = cfg.BodyLeanEnabled;

            // 待机灵动：随机小动作（手势 / 表演由运行时自己挑）
            runtime.IdleRandomGestureEnabled = cfg.IdleRandomGestureEnabled;
            runtime.IdleRandomGestureIntervalSeconds = Math.Clamp(cfg.IdleRandomGestureIntervalSeconds, 8, 60);

            // 桌宠鼠标互动玩法 / 待机灵动（热区是运行时模型空间；UI 只负责把开关推下去）
            runtime.InteractionEnabled = cfg.PetInteractionEnabled;
            runtime.InteractionVoiceEnabled = cfg.PetInteractionVoiceEnabled;
            runtime.PetIdleActionIntervalSeconds = Math.Clamp(cfg.PetIdleActionIntervalSeconds, 8, 30);
            runtime.PetIdleExpressionEnabled = cfg.PetIdleExpressionEnabled;
            runtime.DragPhysicsEnabled = cfg.PetDragPhysicsEnabled;
        }
        catch (Exception ex)
        {
            _viewModel?.Log("应用运行时设置失败：" + ex.Message);
        }

        ApplyFrameRate();
    }

    /// <summary>按配置里的待机动作名找 MotionEntry（空 / 找不到返回 null = 让运行时自己挑）。</summary>
    private static MotionEntry? FindIdleMotion(ModelRuntime runtime, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        foreach (var motion in runtime.Motions)
        {
            if (string.Equals(motion.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) return motion;
        }
        return null;
    }

    /// <summary>帧率上限改了之后重设定时器间隔。</summary>
    public void ApplyFrameRate()
    {
        if (_frameTimer is null) return;
        var fps = Math.Clamp(_viewModel?.Cfg.FpsLimit ?? 30, 15, 60);
        var interval = TimeSpan.FromSeconds(1.0 / fps);
        if (Math.Abs((_frameTimer.Interval - interval).TotalMilliseconds) > 0.5) _frameTimer.Interval = interval;
    }

    // ===================== 帧循环 =====================

    /// <summary>页面 / 桌宠可见性或加载状态变化后调它：决定帧循环开还是关。</summary>
    public void RefreshFrameLoop()
    {
        UpdateFrameLoop();
        ApplyMocapSettings();   // 窗口最小化 / 还原会影响「页面可见」→ 摄像头跟着开 / 关
        ApplyMusicSettings();   // 音乐回环同理
    }

    /// <summary>页面目标挂上来（工具页 Loaded）。</summary>
    public void AttachPageTarget(ILive2DFrameTarget target)
    {
        if (_shutdown) return;
        EnsureInitialized();
        HookWindowClose();
        _pageTarget = target;
        UpdateFrameLoop();
        ApplyMocapSettings();
        ApplyMusicSettings();
        TryBeginMocapSelfTest();
        TryBeginMusicSelfTest();
        TryBeginBodyLeanDemo();
        TryBeginActionDemo();
        TryBeginSpeechSelfTest();
        TryBeginBubbleShot();
        TryBeginInteractionDemo();
        TryBeginAiChatShot();
        TryBeginFeedShot();
        TryBeginTtsAudition();
        TryBeginObservationDemo();
        TryBeginTailWagDemo();
        TryBeginPokeDemo();
        if (IsLoaded)
        {
            try { _runtime!.Tick(TimeSpan.FromMilliseconds(16)); } catch { /* 忽略 */ }
            try { target.RenderFrame(_runtime!); } catch { /* 忽略 */ }
        }
    }

    /// <summary>页面目标摘下来（工具页 Unloaded）。</summary>
    public void DetachPageTarget(ILive2DFrameTarget target)
    {
        if (ReferenceEquals(_pageTarget, target)) _pageTarget = null;
        UpdateFrameLoop();
        ApplyMocapSettings();
        ApplyMusicSettings();
    }

    private void UpdateFrameLoop()
    {
        if (_shutdown) return;

        var pageVisible = _pageTarget is { IsTargetVisible: true };
        var petVisible = _pet?.IsVisible == true;
        var need = _runtime?.IsLoaded == true && (pageVisible || petVisible);

        if (need)
        {
            if (_frameTimer is null)
            {
                _frameTimer = new DispatcherTimer(DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromSeconds(1.0 / Math.Clamp(_viewModel?.Cfg.FpsLimit ?? 30, 15, 60)),
                };
                _frameTimer.Tick += OnFrameTick;
            }
            if (!_frameTimer.IsEnabled)
            {
                _lastFrameTime = _clock.Elapsed;
                _frameTimer.Start();
            }
        }
        else
        {
            _frameTimer?.Stop();
        }

        ScheduleIdleUnload(pageTargetAttached: _pageTarget is not null, petVisible: _pet is not null);
        UpdateAiTickTimer();
    }

    /// <summary>页面 / 桌宠都没了：过一会儿释放模型内存（避免在别的工具页呆着白占 ~100MB）。</summary>
    private void ScheduleIdleUnload(bool pageTargetAttached, bool petVisible)
    {
        if (_runtime is null)
        {
            _idleUnloadTimer?.Stop();
            return;
        }

        if (pageTargetAttached || petVisible)
        {
            _idleUnloadTimer?.Stop();
            return;
        }

        if (_idleUnloadTimer is null)
        {
            _idleUnloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IdleUnloadDelayMs) };
            _idleUnloadTimer.Tick += OnIdleUnloadTick;
        }
        _idleUnloadTimer.Stop();
        _idleUnloadTimer.Start();
    }

    private void OnIdleUnloadTick(object? sender, EventArgs e)
    {
        _idleUnloadTimer?.Stop();
        if (_pageTarget is not null || _pet is not null) return;
        _viewModel?.Log("页面与桌宠都已关闭，释放模型内存（再次打开会重新加载）");
        _viewModel?.SetStatus("模型未加载：点「重新加载模型」或重新打开桌宠");
        DisposeRuntime();
        _viewModel?.AttachRuntime(null, 0);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>每帧：Tick 一次 → 页面渲染 → 桌宠渲染（两边都可见时桌宠降到约 15fps）。</summary>
    private void OnFrameTick(object? sender, EventArgs e)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            _frameTimer?.Stop();
            return;
        }

        var now = _clock.Elapsed;
        var delta = now - _lastFrameTime;
        _lastFrameTime = now;
        if (delta <= TimeSpan.Zero) return;
        // 卡顿 / 系统休眠后别把动作一次快进太多
        if (delta > TimeSpan.FromMilliseconds(200)) delta = TimeSpan.FromMilliseconds(100);

        try
        {
            runtime.Tick(delta);
        }
        catch (Exception ex)
        {
            HandleFrameException(ex);
            return;
        }

        // 说话期间每帧同步状态给运行时（嘴型由运行时驱动 ParamMouthOpenY；动捕有脸时嘴型优先动捕）
        SyncSpeechToRuntime(runtime);

        // 聊天气泡跟随桌宠（拖动 / 缩放 / 多屏时每帧重算位置）
        UpdateBubblePosition();

        // AI 聊天窗贴在桌宠下方 / 旁边，同样每帧跟随
        UpdateAiChatWindowPosition();

        // AI 临时表情 / 鼓嘴到期收回
        UpdateAiMoodEffectsExpiry();
        // 空闲自言自语：每约 2 秒检查一次（内部还有 60~120 秒的随机间隔）
        if (_frameIndex % 60 == 0) TryIdleChatter();

        _frameIndex++;

        var page = _pageTarget;
        var pageVisible = page is { IsTargetVisible: true };
        if (pageVisible)
        {
            var pageWatch = Stopwatch.StartNew();
            try { page!.RenderFrame(runtime); }
            catch (Exception ex) { HandleFrameException(ex); return; }
            _lastPageRenderMs = pageWatch.Elapsed.TotalMilliseconds;
        }

        if (_pet is { IsVisible: true } pet)
        {
            var fpsLimit = Math.Clamp(_viewModel?.Cfg.FpsLimit ?? 30, 15, 60);
            int petSkip;
            if (!pageVisible)
            {
                // 只有桌宠：默认每帧都画；但窗口很大 / 机器吃力（单帧渲染 >25ms，30fps 预算 33ms）
                // 时自动降一半帧率，避免大桌宠把 CPU 顶满（一次性日志说明，不重复刷）。
                var heavy = _lastPetRenderMs > 25;
                if (heavy && !_petOnlySlowLogged)
                {
                    _petOnlySlowLogged = true;
                    var message = $"桌宠渲染约 {_lastPetRenderMs:0} ms/帧，自动降到一半帧率省 CPU" +
                                  "（想更快可以调低「窗口宽」或渲染倍率）";
                    _viewModel?.Log(message);
                    _viewModel?.SetStatus(message);
                }
                else if (!heavy)
                {
                    _petOnlySlowLogged = false;   // 负载下来了：下次再变吃力时重新提示一次
                }

                petSkip = heavy ? 2 : 1;
            }
            else
            {
                // 页面 + 桌宠同时可见：两张大图各渲染一次。实测明显吃力时把桌宠降到约 10fps（页面不受影响），
                // 并在日志 / 状态栏说明一次，免得用户以为掉帧是 bug。
                var heavy = _lastPageRenderMs + _lastPetRenderMs > 25;
                if (heavy && !_dualSlowLogged)
                {
                    _dualSlowLogged = true;
                    var message = $"页面与桌宠同时显示，每帧渲染约 {_lastPageRenderMs + _lastPetRenderMs:0} ms，" +
                                  "桌宠画面自动降到约 10fps（测试页仍按设定帧率）";
                    _viewModel?.Log(message);
                    _viewModel?.SetStatus(message);
                }
                petSkip = heavy
                    ? Math.Max(3, (int)Math.Round(fpsLimit / 10.0))
                    : Math.Max(2, (int)Math.Round(fpsLimit / 15.0));
            }

            if (_frameIndex % petSkip == 0)
            {
                var petWatch = Stopwatch.StartNew();
                try { pet.RenderFrame(runtime); }
                catch (Exception ex) { HandleFrameException(ex); return; }
                _lastPetRenderMs = petWatch.Elapsed.TotalMilliseconds;
            }
        }
        else
        {
            _lastPetRenderMs = 0;
        }

        // 界面上的动作进度 / 参数状态不用每帧刷，每 6 帧刷一次就够（避免无谓的绑定开销）；
        // 主窗口最小化 / 测试页不可见时这些绑定没人看，直接跳过（后台省 CPU）。
        if (pageVisible && _frameIndex % 6 == 0)
        {
            try { _viewModel?.RefreshFrameState(runtime); } catch { /* 忽略 */ }
        }
    }

    /// <summary>帧循环里出错：只记一次并停下，避免每帧刷日志把程序拖死。</summary>
    private void HandleFrameException(Exception exception)
    {
        if (_frameErrorLogged) return;
        _frameErrorLogged = true;
        try { _frameTimer?.Stop(); } catch { /* 忽略 */ }
        _viewModel?.Log("渲染帧出错，已暂停渲染：" + exception.Message);
        _viewModel?.SetStatus("渲染出错：" + exception.Message);
    }

    // ===================== 动作 / 表情 / 参数控制 =====================

    /// <summary>播放动作（loop = null 时用动作自带的循环建议；fadeSeconds = null 时用配置里的淡入淡出时长）。</summary>
}
