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
    public Live2DViewModel EnsureViewModel()
    {
        EnsureInitialized();
        if (_viewModel is null)
        {
            _viewModel = new Live2DViewModel();
            _viewModel.Session = this;
        }
        return _viewModel;
    }

    /// <summary>工具页面打开：恢复配置保存、按需加载模型 / 显示桌宠。</summary>
    public void Activate(Live2DViewModel viewModel)
    {
        if (_shutdown) return;
        EnsureInitialized();
        HookWindowClose();

        _viewModel = viewModel;
        viewModel.Session = this;
        _pageActive = true;
        try { viewModel.NotifyOpened(); } catch { /* 恢复自动保存失败不影响使用 */ }

        // AI 聊天服务：页面一打开就建（设置卡 / 好感度数值要及时显示），设置按当前配置套用
        try { EnsureAiChat(); } catch { /* 聊天服务初始化失败不影响模型 */ }
        ApplyAiSettings();

        // 养成服务：饱食度 / 金币 / 任务（页面或桌宠可见时由 2 秒调度结算）
        try { EnsureCare(); } catch { /* 养成服务初始化失败不影响模型 */ }
        ApplyCareSettings();

        EnsureModelLoaded();
        ApplyRuntimeSettings();
        UpdateFrameLoop();
        ApplyMocapSettings();
        ApplyMusicSettings();
        TryBeginSwayDemo();
        TryBeginFaceDemo();
        TryBeginEyeDemo();
        TryBeginMocapSelfTest();
        TryBeginMusicSelfTest();
        TryBeginBodyLeanDemo();
        TryBeginActionDemo();
        TryBeginSpeechSelfTest();
        TryBeginBubbleShot();
        TryBeginInteractionDemo();
        if (_idleChatterNextAt == TimeSpan.MinValue)
        {
            _idleChatterNextAt = _clock.Elapsed + TimeSpan.FromSeconds(Random.Shared.Next(60, 120));
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>工具页面关闭（切走 / 回主页）；桌宠还开着就继续跑。</summary>
    public void Deactivate(Live2DViewModel? viewModel = null)
    {
        if (viewModel is not null && !ReferenceEquals(viewModel, _viewModel)) return;
        _pageActive = false;
        _pageTarget = null;
        UpdateFrameLoop();
        ApplyMocapSettings();   // 页面关掉且桌宠也没开 → 关摄像头
        ApplyMusicSettings();   // 同理：音频回环也释放

        // 页面关了、桌宠也没开：别让模型一直盯着一个不存在的鼠标
        if (_pet is null)
        {
            try { _runtime?.ClearEyeTrackingTarget(); } catch { /* 忽略 */ }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>程序退出：关桌宠、停帧循环、释放模型、把配置落盘。</summary>
    public void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;

        UnhookWindowClose();
        try { _loadCts?.Cancel(); } catch { /* 忽略 */ }
        _loadCts = null;
        _loadTask = null;
        _loading = false;

        try { _frameTimer?.Stop(); } catch { /* 忽略 */ }
        try { _idleUnloadTimer?.Stop(); } catch { /* 忽略 */ }
        _frameTimer = null;
        _idleUnloadTimer = null;

        ClosePetInternal(raiseEvent: false);
        DisposeMocapBlocking();
        DisposeMusicBlocking();
        DisposeSpeechBlocking();
        DisposeAiBlocking();
        DisposeCareBlocking();
        DisposeRuntime();

        try { _viewModel?.ConfigStore.SaveNow(); } catch { /* 退出流程忽略 */ }
        try { _viewModel?.NotifyClosed(); } catch { /* 忽略 */ }
    }

    /// <summary>立刻保存配置（桌宠拖动 / 缩放 / 切换设置后调用，防抖窗口内的改动也不会丢）。</summary>
    public void SaveConfigNow()
    {
        try { _viewModel?.ConfigStore.SaveNow(); } catch { /* 忽略 */ }
    }

    // ===================== 模型加载 =====================

    /// <summary>
    /// 按需加载模型（已加载 / 正在加载时什么都不做）。
    /// <para>普通启动走后台线程（不卡界面）；开发调试截图模式（<see cref="IsDebugShotMode"/>）下
    /// 在 UI 线程同步加载，保证外壳截图时画面已经出来。</para>
    /// </summary>
    public void EnsureModelLoaded()
    {
        if (_shutdown) return;
        EnsureInitialized();
        HookWindowClose();
        if (_runtime is not null || _loadTask is not null || _loading) return;

        var vm = EnsureViewModel();
        _loading = true;
        _loadProgress = 0;
        _lastReportedProgress = -1;
        _loadError = null;
        _frameErrorLogged = false;
        vm.SetLoadStarted();
        StateChanged?.Invoke(this, EventArgs.Empty);

        if (IsDebugShotMode)
        {
            // 截图模式：同步加载（UI 线程阻塞 1~3 秒，换来 1200ms 后截图里有最终画面）
            vm.Log("截图模式：同步加载模型…");
            DoLoad(vm, CancellationToken.None);
            return;
        }

        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;
        vm.Log("开始异步加载模型…");
        _loadTask = Task.Run(() => DoLoad(vm, token), token);
    }

    /// <summary>重新加载模型（换模型文件夹 / 改纹理尺寸后调用）。</summary>
    public void ReloadModel()
    {
        if (_shutdown) return;
        try { _loadCts?.Cancel(); } catch { /* 忽略 */ }
        _loadCts = null;
        _loadTask = null;
        _loading = false;
        _loadError = null;

        DisposeRuntime();
        _viewModel?.AttachRuntime(null, 0);
        _viewModel?.SetLoadStarted();
        _viewModel?.Log("重新加载模型…");
        EnsureModelLoaded();
    }

    /// <summary>真正做加载（后台线程 / 截图模式的 UI 线程都会走到这里）。</summary>
    private void DoLoad(Live2DViewModel vm, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            if (_shutdown) return;
            var cfg = vm.Cfg;
            var folder = string.IsNullOrWhiteSpace(cfg.ModelFolder)
                ? Live2DModelAsset.BuiltInModelDirectory
                : cfg.ModelFolder.Trim();
            var asset = Live2DModelAsset.Discover(folder);
            vm.Log($"模型资源：{asset.Name}（{asset.Directory}）");

            var textureSize = IsDebugShotMode ? 2048 : ClampTextureSize(cfg.TextureMaxSize);
            var options = new RuntimeLoadOptions
            {
                TextureMaxSize = textureSize,
                IdleMotionName = string.IsNullOrWhiteSpace(cfg.IdleMotion) ? null : cfg.IdleMotion.Trim(),
                Progress = progress => ReportLoadProgress(vm, progress),
                Log = message => vm.Log(message),
                CancellationToken = cancellationToken,
            };

            // Core 自己的日志也转进界面日志（加载失败时能看出 moc / 纹理哪一步出的问题）
            try { CubismCore.SetLogHandler(message => vm.Log("[Core] " + message)); } catch { /* 忽略 */ }
            ModelRuntime runtime;
            try
            {
                runtime = ModelRuntime.Load(asset, options);
            }
            finally
            {
                try { CubismCore.SetLogHandler(null); } catch { /* 忽略 */ }
            }

            watch.Stop();
            if (_shutdown || cancellationToken.IsCancellationRequested)
            {
                try { runtime.Dispose(); } catch { /* 忽略 */ }
                return;
            }

            vm.Ui(() => FinishLoad(vm, runtime, watch.Elapsed.TotalMilliseconds));
        }
        catch (OperationCanceledException)
        {
            // 页面 / 程序关闭时取消：什么都不用做
        }
        catch (Exception ex)
        {
            watch.Stop();
            vm.Ui(() => FailLoad(vm, ex));
        }
    }

    /// <summary>加载进度回调（可能来自后台线程；节流后切 UI 线程更新进度条）。</summary>
    private void ReportLoadProgress(Live2DViewModel vm, double progress)
    {
        if (!double.IsFinite(progress)) return;
        progress = Math.Clamp(progress, 0, 1);
        if (progress < 1 && progress - _lastReportedProgress < 0.01) return;
        _lastReportedProgress = progress;
        vm.Ui(() =>
        {
            _loadProgress = progress;
            vm.SetLoadProgress(progress);
        });
    }

    private static int ClampTextureSize(int value) => value switch
    {
        <= 1024 => 1024,
        <= 2048 => 2048,
        _ => 4096,
    };

    /// <summary>加载成功（UI 线程）：接上运行时、建桌宠渲染器、开始帧循环、渲染第一帧。</summary>
    private void FinishLoad(Live2DViewModel vm, ModelRuntime runtime, double loadMilliseconds)
    {
        if (_shutdown)
        {
            try { runtime.Dispose(); } catch { /* 忽略 */ }
            return;
        }

        _runtime = runtime;
        _lastLoadMilliseconds = loadMilliseconds;
        _loading = false;
        _loadProgress = 1;
        _loadError = null;
        _loadTask = null;
        _loadCts = null;

        // 桌宠鼠标互动：热区点击 / 抚摸 / 捏脸 → 运行时抛 voice event → 会话挑台词说话（气泡 + 口型）
        try { runtime.InteractionHappened += OnInteractionHappened; } catch { /* 运行时还没实现互动事件 */ }
        try { runtime.InteractionTriggered += OnInteractionTriggered; } catch { /* 旧运行时没有这个事件 */ }

        // 桌宠用独立的渲染器（只共享只读纹理）：页面和桌宠同时显示时各画各的位图，互不覆盖。
        // 桌宠窗口是 AllowsTransparency 分层透明窗口（WPF 软件合成，D3DImage 在里面会闪），
        // 所以出图走「GPU 渲染 → 读回 WriteableBitmap」通道（光栅化仍在显卡上，见 GpuPresenter 注释）。
        _petRenderer = null;
        try
        {
            _petRenderer = new CubismRenderer(runtime.Renderer.Textures, useD3DImagePresentation: false);
        }
        catch (Exception ex)
        {
            vm.Log("桌宠独立渲染器创建失败（桌宠将复用页面渲染器）：" + ex.Message);
        }

        vm.AttachRuntime(runtime, loadMilliseconds);
        ApplyRuntimeSettings();
        AssignMocapToRuntime();
        ApplyMocapSettings();
        ApplyMusicSettings();
        vm.Log($"模型加载完成：{runtime.ModelName}，用时 {loadMilliseconds:0} ms" +
               $"（动作 {runtime.Motions.Count} 个，表情 {runtime.Expressions.Count} 个）");
        vm.SetStatus("模型已就绪");

        // 截图 / 验收用的演示钩子放在「模型已就绪」之后：状态栏能显示演示提示
        TryBeginSwayDemo();
        TryBeginFaceDemo();
        TryBeginEyeDemo();
        TryBeginMocapSelfTest();
        TryBeginMusicSelfTest();
        TryBeginBodyLeanDemo();
        TryBeginActionDemo();
        TryBeginSpeechSelfTest();
        TryBeginBubbleShot();
        TryBeginInteractionDemo();

        UpdateFrameLoop();
        RenderFirstFrame();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>加载失败（UI 线程）：界面显示错误 + 日志，桌宠窗口保持透明（不会崩）。</summary>
    private void FailLoad(Live2DViewModel vm, Exception exception)
    {
        _loading = false;
        _loadProgress = 0;
        _loadTask = null;
        _loadCts = null;
        _loadError = exception.Message;
        DisposeRuntime();

        var message = "模型加载失败：" + exception.Message;
        vm.Log(message);
        try { vm.Log(exception.ToString()); } catch { /* 忽略 */ }
        vm.SetLoadFailed(exception.Message);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>释放当前模型（页面 / 桌宠都不用了、重新加载前、程序退出时）。</summary>
    private void DisposeRuntime()
    {
        var runtime = _runtime;
        _runtime = null;
        var petRenderer = _petRenderer;
        _petRenderer = null;

        try { if (runtime is not null) runtime.InteractionHappened -= OnInteractionHappened; } catch { /* 忽略 */ }
        try { if (runtime is not null) runtime.InteractionTriggered -= OnInteractionTriggered; } catch { /* 忽略 */ }
        try { petRenderer?.Dispose(); } catch { /* 忽略 */ }
        try { runtime?.Dispose(); } catch { /* 忽略 */ }

        _frameIndex = 0;
    }

    /// <summary>加载完成后立刻出一帧（截图模式要保证 Bitmap 已生成，不能等定时器）。</summary>
    private void RenderFirstFrame()
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        try { runtime.Tick(TimeSpan.FromMilliseconds(16)); } catch { /* 一帧失败不影响后面 */ }

        var page = _pageTarget;
        if (page is { IsTargetVisible: true })
        {
            try { page.RenderFrame(runtime); } catch { /* 渲染异常由帧循环统一处理 */ }
        }
        if (_pet is { IsVisible: true } pet)
        {
            try { pet.RenderFrame(runtime); } catch { /* 同上 */ }
        }
        try { _viewModel?.RefreshFrameState(runtime); } catch { /* 忽略 */ }
    }

    // ===================== 设置 / 帧率 =====================

    /// <summary>把配置里的运行时开关（物理 / 待机 / 眨眼 / 眼控强度 / 待机动作）推给模型运行时。</summary>
}
