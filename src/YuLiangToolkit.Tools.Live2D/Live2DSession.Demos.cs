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
    public void StartSwayDemo(double seconds = 3.0)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        try
        {
            runtime.StartSwayDemo(Math.Clamp(seconds, 0.5, 60));
            _viewModel?.Log($"身体晃动：摇一摇 {seconds:0.0} 秒（{_viewModel?.Cfg.BodySwayMode ?? "左右摇"}）");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("摇一摇失败：" + ex.Message);
        }
    }

    /// <summary>停止「摇一摇」演示（不动「开启身体晃动」配置）。</summary>
    public void StopSwayDemo()
    {
        try { _runtime?.StopSwayDemo(); } catch { /* 忽略 */ }
    }

    /// <summary>开发调试（<c>YLT_LIVE2D_SWAY_DEMO=1</c>）：打开页面自动左右摇 15° / 0.5Hz 并演示 10 秒。</summary>
    private void TryBeginSwayDemo()
    {
        if (_swayDemoApplied) return;
        if (Environment.GetEnvironmentVariable("YLT_LIVE2D_SWAY_DEMO") is not ("1" or "on" or "true")) return;
        if (_viewModel is null || _runtime?.IsLoaded != true) return;

        _swayDemoApplied = true;
        var cfg = _viewModel.Cfg;
        cfg.BodySwayEnabled = true;
        cfg.BodySwayMode = "左右摇";
        cfg.BodySwayAmplitude = 15;
        cfg.BodySwaySpeed = 0.5;
        cfg.BodySwayHeadFollow = 0.35;
        ApplyRuntimeSettings();
        try { _runtime.StartSwayDemo(10); } catch { /* 忽略 */ }
        _viewModel.RefreshAllBindings();
        _viewModel.SetStatus("截图模式：身体晃动演示 10 秒（左右摇 15° / 0.5Hz）");
        _viewModel.Log("截图模式（YLT_LIVE2D_SWAY_DEMO）：已启用身体晃动演示 10 秒（左右摇 15° / 0.5Hz）");
    }

    // ===================== 开发调试：面部测试 / 鼠标跟随演示 =====================

    /// <summary>
    /// 开发调试（<c>YLT_LIVE2D_FACE_DEMO</c>）：打开页面自动应用一个「面部测试」预设，
    /// 方便截图里直接看到吐舌头等效果。值可以是预设名（tongue/open/pucker/smile/wink/rolleyes/reset）
    /// 或中文（吐舌头/张嘴/撅嘴/微笑/眨眼/翻白眼/重置面部），<c>1</c> = 吐舌头。
    /// 同时关掉眼睛跟随 / 自动眨眼 / 动捕，避免它们每帧把这些参数覆盖掉。
    /// </summary>
    private void TryBeginFaceDemo()
    {
        if (_faceDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_FACE_DEMO")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null || _runtime?.IsLoaded != true) return;

        _faceDemoApplied = true;
        var preset = raw.ToLowerInvariant() switch
        {
            "1" or "on" or "true" => "tongue",
            "吐舌头" => "tongue",
            "张嘴" => "open",
            "撅嘴" => "pucker",
            "微笑" => "smile",
            "眨眼" => "wink",
            "翻白眼" => "rolleyes",
            "重置面部" => "reset",
            _ => raw.ToLowerInvariant(),
        };

        var cfg = _viewModel.Cfg;
        cfg.EyeTracking = false;    // 手动面部值不被眼睛跟随每帧覆盖
        cfg.AutoBlink = false;      // 不被自动眨眼覆盖
        cfg.MocapEnabled = false;   // 动捕也先关（截图验收不碰摄像头）
        ApplyRuntimeSettings();
        ApplyMocapSettings();
        _viewModel.RefreshAllBindings();
        _viewModel.ApplyFacePreset(preset);
        _viewModel.RefreshAllBindings();
        _viewModel.SetStatus("截图模式：已应用面部预设 " + Live2DViewModel.FacePresetDisplayName(preset));
        _viewModel.Log("截图模式（YLT_LIVE2D_FACE_DEMO）：已关闭眼控/自动眨眼/动捕，并应用面部预设 " + preset);
        _ = ReportFaceDemoResultAsync(preset);
    }

    /// <summary>面部演示：0.8 秒后把「实际参数值」写 Data\live2d\face-demo.log（验收证据，便于判断哪些值被运行时覆盖）。</summary>
    private async Task ReportFaceDemoResultAsync(string preset)
    {
        await Task.Delay(800);

        var viewModel = _viewModel;
        if (viewModel is null) return;
        viewModel.Ui(() =>
        {
            try
            {
                var text =
                    $"面部预设：{preset}（{Live2DViewModel.FacePresetDisplayName(preset)}）" + Environment.NewLine +
                    $"关闭的接管：EyeTracking={viewModel.Cfg.EyeTracking}，AutoBlink={viewModel.Cfg.AutoBlink}，" +
                    $"MocapEnabled={viewModel.Cfg.MocapEnabled}" + Environment.NewLine + Environment.NewLine +
                    "800ms 后从模型读回的实际参数值：" + Environment.NewLine +
                    viewModel.BuildFaceValuesSnapshot();
                viewModel.Storage.WriteText("face-demo.log", text);
                viewModel.Log("截图模式：面部预设的实际参数值已写入 Data\\live2d\\face-demo.log");
            }
            catch (Exception ex)
            {
                viewModel.Log("面部演示证据写入失败：" + ex.Message);
            }
        });
    }

    /// <summary>
    /// 开发调试（<c>YLT_LIVE2D_EYE_DEMO=down|up|left|right</c>）：把眼睛跟随目标设到画布外对应方向，
    /// 0.8 秒后把 ParamEyeBallX/Y、ParamAngleX/Y 写进日志，用来验证「低头灵敏度」等滑杆链路。
    /// </summary>
    private void TryBeginEyeDemo()
    {
        if (_eyeDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_EYE_DEMO")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null || _runtime?.IsLoaded != true) return;

        _eyeDemoApplied = true;
        try
        {
            var model = _runtime.Model;
            var canvasWidth = (float)Math.Max(1.0, model.CanvasWidthPixels);
            var canvasHeight = (float)Math.Max(1.0, model.CanvasHeightPixels);
            var (canvasX, canvasY) = raw switch
            {
                "up" => (canvasWidth * 0.5f, -canvasHeight * 0.6f),
                "left" => (-canvasWidth * 0.6f, canvasHeight * 0.5f),
                "right" => (canvasWidth * 1.6f, canvasHeight * 0.5f),
                _ => (canvasWidth * 0.5f, canvasHeight * 1.6f),   // down（默认）
            };

            var cfg = _viewModel.Cfg;
            cfg.EyeTracking = true;
            ApplyRuntimeSettings();
            _viewModel.RefreshAllBindings();
            _runtime.SetEyeTrackingTarget(canvasX, canvasY);
            _viewModel.Log($"截图模式（YLT_LIVE2D_EYE_DEMO）：眼睛跟随目标设为画布 ({canvasX:0},{canvasY:0})（{raw}）");
            _ = ReportEyeDemoResultAsync(raw);
        }
        catch (Exception ex)
        {
            _viewModel.Log("眼控演示失败：" + ex.Message);
        }
    }

    private async Task ReportEyeDemoResultAsync(string direction)
    {
        await Task.Delay(800);

        var viewModel = _viewModel;
        if (viewModel is null) return;
        viewModel.Ui(() =>
        {
            try
            {
                var model = _runtime?.Model;
                if (model is null) return;
                double Value(string id) => model.FindParameter(id)?.Value ?? 0;
                var text =
                    $"眼睛跟随目标方向：{direction}" + Environment.NewLine +
                    $"ParamEyeBallX={Value("ParamEyeBallX"):0.000}  ParamEyeBallY={Value("ParamEyeBallY"):0.000}" +
                    Environment.NewLine +
                    $"ParamAngleX={Value("ParamAngleX"):0.000}  ParamAngleY={Value("ParamAngleY"):0.000}" +
                    Environment.NewLine +
                    $"滑杆：横向 {viewModel.EyeTrackingHorizontalGain:0.00} / 抬头 {viewModel.EyeTrackingUpGain:0.00} / " +
                    $"低头 {viewModel.EyeTrackingDownGain:0.00} / 偏移 {viewModel.EyeTrackingVerticalOffset:0.00}" +
                    Environment.NewLine + "（目标在画布外对应方向；低头时 ParamEyeBallY 应为负、ParamAngleY 为负附近）";
                viewModel.Storage.WriteText("eye-demo.log", text);
                viewModel.Log(
                    $"眼睛跟随验证（目标：{direction}）→ ParamEyeBallX={Value("ParamEyeBallX"):0.00} " +
                    $"ParamEyeBallY={Value("ParamEyeBallY"):0.00} ParamAngleX={Value("ParamAngleX"):0.00} " +
                    $"ParamAngleY={Value("ParamAngleY"):0.00}；滑杆：横向 {viewModel.EyeTrackingHorizontalGain:0.00} / " +
                    $"抬头 {viewModel.EyeTrackingUpGain:0.00} / 低头 {viewModel.EyeTrackingDownGain:0.00} / " +
                    $"偏移 {viewModel.EyeTrackingVerticalOffset:0.00}（已写 Data\\live2d\\eye-demo.log）");
            }
            catch
            {
                // 模型正在切换：忽略
            }
        });
    }

    // ===================== 音乐跟唱 · 律动（WASAPI 回环采集） =====================

    /// <summary>
    /// 按配置让音乐回环数据源对齐目标状态：该开就开、该关就关。
    /// <para>灵敏度 / 模式 / 强度变更只更新属性，<b>不重启采集</b>；只有开关关闭才 StopAsync + Dispose。</para>
    /// <para>可快速连续调用（revision + 信号量串行，只让最后一次请求落地）。</para>
    /// </summary>
    public void ApplyMusicSettings()
    {
        if (_shutdown) return;
        _ = ReconcileMusicAsync();
    }

    private async Task ReconcileMusicAsync()
    {
        var revision = Interlocked.Increment(ref _musicRevision);
        try { await _musicGate.WaitAsync(); }
        catch (ObjectDisposedException) { return; }

        try
        {
            if (_shutdown || revision != Volatile.Read(ref _musicRevision)) return;

            var cfg = _viewModel?.Cfg;
            if (cfg is null)
            {
                await DisposeMusicAsync();
                RaiseMusicStateChanged();
                return;
            }

            // 截图 / 桌宠截图模式绝不启动采集（保持截图流程干净；也不会去碰系统声音）
            var wantRunning = cfg.MusicReactiveEnabled && IsPageOrPetVisible && !IsDebugShotMode;

            if (!wantRunning)
            {
                await DisposeMusicAsync();
                RaiseMusicStateChanged();
                return;
            }

            if (_music is null)
            {
                _music = new MusicReactiveSource();
                _music.Sensitivity = Math.Clamp(cfg.MusicReactiveSensitivity, 0.3, 3);
                _music.StateChanged += OnMusicStateChanged;
                _musicStartError = null;
                _lastLoggedMusicError = null;

                var watch = Stopwatch.StartNew();
                var started = await _music.StartAsync();
                watch.Stop();
                if (revision != Volatile.Read(ref _musicRevision)) { RaiseMusicStateChanged(); return; }

                if (started)
                {
                    _musicStartError = null;
                    AssignMusicToRuntime();
                    var media = DescribeMusicMedia(_music);
                    _viewModel?.Log($"音乐跟唱：音频回环采集已启动（灵敏度 {_music.Sensitivity:0.00}，" +
                                    $"启动耗时 {watch.ElapsedMilliseconds} ms，{(media.Length == 0 ? "SMTC 暂无媒体信息" : media)}）");
                }
                else
                {
                    _musicStartError = _music.LastError ?? "启动失败（没有播放设备 / 被其它程序独占 / 系统不支持回环）";
                    _viewModel?.Log("音乐跟唱启动失败：" + _musicStartError);
                    await DisposeMusicAsync();
                }
            }
            else
            {
                // 已经在跑：配置变更只更新属性（不重启采集）
                _music.Sensitivity = Math.Clamp(cfg.MusicReactiveSensitivity, 0.3, 3);
                AssignMusicToRuntime();
            }

            RaiseMusicStateChanged();
        }
        catch (Exception ex)
        {
            _musicStartError = ex.Message;
            _viewModel?.Log("音乐跟唱异常：" + ex.Message);
            RaiseMusicStateChanged();
        }
        finally
        {
            try { _musicGate.Release(); } catch { /* 已释放 */ }
        }
    }

    /// <summary>把数据源交给模型运行时（运行时只依赖 IMusicReactiveProvider 读快照）。</summary>
    private void AssignMusicToRuntime()
    {
        var runtime = _runtime;
        if (runtime is null) return;
        try { runtime.Music = _music; } catch { /* 模型还没加载完 */ }
    }

    /// <summary>关闭采集并释放（页面 + 桌宠都不可见 / 开关关掉时）。</summary>
    private async Task DisposeMusicAsync()
    {
        var source = _music;
        _music = null;
        if (source is null) { AssignMusicToRuntime(); return; }

        try { source.StateChanged -= OnMusicStateChanged; } catch { /* 忽略 */ }
        try { await source.StopAsync(); } catch { /* 忽略 */ }
        try { source.Dispose(); } catch { /* 忽略 */ }
        AssignMusicToRuntime();
    }

    /// <summary>程序退出 / 主窗口关闭时的同步释放（不能再 await）。</summary>
    private void DisposeMusicBlocking()
    {
        var source = _music;
        _music = null;
        if (source is null) { AssignMusicToRuntime(); return; }

        try { source.StateChanged -= OnMusicStateChanged; } catch { /* 忽略 */ }
        try { source.Dispose(); } catch { /* 忽略 */ }
        AssignMusicToRuntime();
    }

    private void OnMusicStateChanged(object? sender, EventArgs e)
    {
        var error = _music?.LastError;
        if (!string.IsNullOrEmpty(error) && !string.Equals(error, _lastLoggedMusicError, StringComparison.Ordinal))
        {
            _lastLoggedMusicError = error;
            _viewModel?.Log("音乐跟唱状态：" + error);
        }
        _viewModel?.Ui(RaiseMusicStateChanged);
    }

    private void RaiseMusicStateChanged()
    {
        try { MusicStateChanged?.Invoke(this, EventArgs.Empty); } catch { /* 订阅方异常不影响采集 */ }
    }

    /// <summary>配置里的识别模式字符串 → 运行时 enum。</summary>
    private static MusicVocalMode MapMusicMode(string? mode) => mode switch
    {
        "强制跟唱" => MusicVocalMode.ForceVocal,
        "强制纯音乐" => MusicVocalMode.ForceInstrumental,
        _ => MusicVocalMode.Auto,
    };

    /// <summary>媒体信息一句话（歌名 - 歌手 · 播放器应用；都没有返回空串）。</summary>
    private static string DescribeMusicMedia(MusicReactiveSource? source)
    {
        if (source is null) return "";
        var title = source.MediaTitle?.Trim() ?? "";
        var artist = source.MediaArtist?.Trim() ?? "";
        var app = source.MediaApp?.Trim() ?? "";
        if (title.Length == 0 && artist.Length == 0 && app.Length == 0) return "";

        var text = title.Length > 0 ? title : "（未知歌曲）";
        if (artist.Length > 0) text += " - " + artist;
        if (app.Length > 0) text += " · " + app;
        return text;
    }

    // ===================== 开发调试：全身轻晃（以脚为支点）演示 =====================

    /// <summary>
    /// 开发调试（<c>YLT_LIVE2D_LEAN_DEMO</c>）：截图 / 验收用。
    /// <list type="bullet">
    /// <item>值是数字（例如 <c>0.6</c> / <c>-0.6</c>）：只把预览 / 桌宠的倾斜角临时钉住
    /// （<b>仅 UI 渲染层</b>，不改运行时数值、不写配置），方便截 +0.6° / -0.6° 两张相位对比图；</item>
    /// <item>同时把运行时真实 <c>BodyLeanDegrees</c> 采样 1 秒写 <c>Data\live2d\bodylean-demo.log</c>
    /// （证明运行时角度确实在变、UI 跟随的是同一条值）；</item>
    /// <item>带 <c>YLT_LIVE2D_LEAN_DEMO_EXIT=1</c> 时写完日志自动退出（自动验收用）。</item>
    /// </list>
    /// </summary>
    private void TryBeginBodyLeanDemo()
    {
        if (_bodyLeanDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_LEAN_DEMO")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null || _runtime?.IsLoaded != true) return;
        _bodyLeanDemoApplied = true;

        double? overrideDegrees = null;
        // "1"/"on"/"true" = 只记录运行时角度（不覆盖 UI 角度）；其它能解析成数字的才固定 UI 倾斜角
        var logOnly = raw is "1" or "on" or "true";
        if (!logOnly && double.TryParse(raw, out var parsed))
        {
            overrideDegrees = Math.Clamp(parsed, -30, 30);
            _viewModel.LeanOverrideDegrees = overrideDegrees;
            _viewModel.SetStatus($"截图模式：倾斜角固定 {overrideDegrees.Value:+0.00;-0.00;0.00}°（仅 UI 演示）");
        }
        else if (!logOnly)
        {
            return;
        }

        _ = ReportBodyLeanAsync(overrideDegrees);
    }

    /// <summary>
    /// 采样运行时 BodyLeanDegrees 写日志（UI 线程每 100ms 读一次，共 2.5 秒）。
    /// 用 UI 线程读是为了和帧循环（Tick）同一个线程、看到的是最新值，不用管跨线程可见性。
    /// </summary>
    private async Task ReportBodyLeanAsync(double? overrideDegrees)
    {
        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null) return;

        var exitAfter = Environment.GetEnvironmentVariable("YLT_LIVE2D_LEAN_DEMO_EXIT") is "1" or "on" or "true";
        try
        {
            var lines = new List<string>();
            double min = double.MaxValue, max = double.MinValue;
            double lastTickMs = 0;            for (var i = 0; i < 25; i++)
            {
                await Task.Delay(100);

                double value;
                try { value = runtime.BodyLeanDegrees; }
                catch { continue; }
                if (!double.IsFinite(value)) continue;

                min = Math.Min(min, value);
                max = Math.Max(max, value);
                try { lastTickMs = runtime.LastTickMilliseconds; } catch { /* 忽略 */ }
                lines.Add($"{i * 100,6} ms    {value:+0.000;-0.000;0.000}°");
            }

            var builder = new System.Text.StringBuilder();
            builder.AppendLine("全身轻晃（以脚为支点）演示 / 验收记录");
            builder.AppendLine($"UI 倾斜角覆盖：{(overrideDegrees is { } degrees ? degrees.ToString("+0.00;-0.00;0.00") + "°（仅渲染层，不改运行时 / 不写配置）" : "无（跟随 runtime.BodyLeanDegrees）")}");
            builder.AppendLine($"BodyLeanEnabled={viewModel.Cfg.BodyLeanEnabled}（配置；true = 以脚为轴整身轻倾）");
            builder.AppendLine($"页面在前台={viewModel.Session.IsPageActive}；最近一帧 Tick={lastTickMs:0.000} ms");
            builder.AppendLine(min <= max
                ? $"2.5 秒内 BodyLeanDegrees 范围：{min:+0.000;-0.000;0.000}° ~ {max:+0.000;-0.000;0.000}°"
                : "2.5 秒内没有读到 BodyLeanDegrees");
            builder.AppendLine();
            builder.AppendLine("时刻       BodyLeanDegrees");
            foreach (var line in lines) builder.AppendLine(line);

            try { viewModel.Storage.WriteText("bodylean-demo.log", builder.ToString()); }
            catch (Exception ex) { viewModel.Log("轻晃验证日志写入失败：" + ex.Message); }

            viewModel.Log("轻晃验证：运行时长倾角已写 Data\\live2d\\bodylean-demo.log" +
                          (overrideDegrees is { } fixedDegrees
                              ? $"；UI 倾斜角临时固定 {fixedDegrees:+0.00;-0.00;0.00}°（仅渲染层）"
                              : ""));
        }
        catch (Exception ex)
        {
            viewModel.Log("轻晃验证失败：" + ex.Message);
        }

        if (exitAfter)
        {
            await Task.Delay(200);
            Application.Current?.Shutdown();
        }
    }

    // ===================== 开发调试：音乐链路自测 =====================

    /// <summary>
    /// 开发调试（<c>YLT_LIVE2D_MUSIC_SELFTEST=1</c>）：页面打开后自动启用音乐模块并采样 8 秒，
    /// 把「采集是否启动 / 采样次数 / IsPlaying 占比 / Kind 分布 / 平均 RMS·VocalScore·Confidence·BPM /
    /// 音高有效率 / SMTC 歌名歌手应用 / LastError」写 <c>Data\live2d\music-selftest.log</c>。
    /// <para>只写数字和媒体信息，<b>不保存任何音频</b>；<c>YLT_LIVE2D_MUSIC_SELFTEST_EXIT=1</c> 写完后退出。</para>
    /// </summary>
    private void TryBeginMusicSelfTest()
    {
        if (_musicSelfTestStarted) return;
        if (Environment.GetEnvironmentVariable("YLT_LIVE2D_MUSIC_SELFTEST") is not ("1" or "on" or "true")) return;
        if (_viewModel is null || !IsPageOrPetVisible) return;
        _musicSelfTestStarted = true;
        _ = RunMusicSelfTestAsync();
    }

    private async Task RunMusicSelfTestAsync()
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;

        var lines = new List<string>();
        void Line(string text)
        {
            lines.Add(text);
            viewModel.Log("[音乐自测] " + text);
        }

        var exitAfter = Environment.GetEnvironmentVariable("YLT_LIVE2D_MUSIC_SELFTEST_EXIT") is "1" or "on" or "true";
        var cfg = viewModel.Cfg;
        var originalEnabled = cfg.MusicReactiveEnabled;

        try
        {
            cfg.MusicReactiveEnabled = true;
            viewModel.RefreshAllBindings();
            ApplyRuntimeSettings();
            ApplyMusicSettings();

            // 等采集启动（最多 12 秒；没有播放设备 / 被独占时 LastError 会有原因）
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 12_000 && !IsMusicRunning && string.IsNullOrEmpty(MusicStartError))
            {
                await Task.Delay(100);
            }

            var source = _music;
            if (source is null || !source.IsRunning)
            {
                Line($"FAIL 音频回环采集未启动：{(string.IsNullOrEmpty(MusicStartError) ? "超时（12 秒）" : MusicStartError)}");
                return;
            }

            var mediaAtStart = DescribeMusicMedia(source);
            Line($"OK 音频回环采集已启动：{(mediaAtStart.Length == 0 ? "SMTC 暂无媒体信息" : mediaAtStart)}" +
                 (string.IsNullOrEmpty(source.LastError) ? "；LastError=无" : "；LastError=" + source.LastError));

            // 采样 8 秒：后台线程 + Thread.Sleep 计时稳定；只读 Latest 快照，不接触任何音频数据
            var sample = await Task.Run(() =>
            {
                var total = 0;
                var latestCount = 0;
                var playingCount = 0;
                var pitchValidCount = 0;
                var silentKinds = 0;
                var instrumentalKinds = 0;
                var vocalKinds = 0;
                var unknownKinds = 0;
                double rmsSum = 0, vocalSum = 0, confidenceSum = 0, bpmSum = 0, pitchSum = 0;
                var bpmCount = 0;
                var watched = Stopwatch.StartNew();
                while (watched.ElapsedMilliseconds < 8_000)
                {
                    Thread.Sleep(250);
                    total++;

                    var latest = source.Latest;
                    if (latest is null) continue;
                    latestCount++;
                    if (latest.IsPlaying) playingCount++;
                    switch (latest.Kind)
                    {
                        case MusicContentKind.Silent: silentKinds++; break;
                        case MusicContentKind.Instrumental: instrumentalKinds++; break;
                        case MusicContentKind.VocalSong: vocalKinds++; break;
                        default: unknownKinds++; break;
                    }

                    rmsSum += latest.Rms;
                    vocalSum += latest.VocalScore;
                    confidenceSum += latest.Confidence;
                    if (latest.Bpm > 0) { bpmSum += latest.Bpm; bpmCount++; }
                    if (latest.PitchValid) { pitchValidCount++; pitchSum += latest.PitchHz; }
                }

                return (total, latestCount, playingCount, pitchValidCount, silentKinds, instrumentalKinds,
                    vocalKinds, unknownKinds, rmsSum, vocalSum, confidenceSum, bpmSum, bpmCount, pitchSum);
            });

            var totalDenominator = Math.Max(1, sample.total);
            var latestDenominator = Math.Max(1, sample.latestCount);

            Line($"OK 8 秒采样 {sample.total} 次：Latest 非 null {sample.latestCount}/{sample.total} 次，" +
                 $"IsPlaying 占比 {sample.playingCount * 100.0 / totalDenominator:0.0}%");
            Line($"OK 内容类型分布：静音 {sample.silentKinds} / 纯音乐 {sample.instrumentalKinds} / " +
                 $"带歌词 {sample.vocalKinds} / 未识别 {sample.unknownKinds}（机器没放音乐时全静音属正常）");
            Line($"OK 平均数值：RMS {sample.rmsSum / latestDenominator:0.000}，" +
                 $"VocalScore {sample.vocalSum / latestDenominator:0.000}，" +
                 $"Confidence {sample.confidenceSum / latestDenominator:0.000}，" +
                 $"BPM {(sample.bpmCount > 0 ? (sample.bpmSum / sample.bpmCount).ToString("0.0") : "—")}");
            Line($"OK 音高（YIN）：有效 {sample.pitchValidCount}/{sample.latestCount} 次" +
                 (sample.pitchValidCount > 0 ? $"，平均 {sample.pitchSum / sample.pitchValidCount:0.0} Hz" : "（静音时没有音高属正常）"));
            var mediaAtEnd = DescribeMusicMedia(source);
            Line($"OK SMTC 媒体信息：{(mediaAtEnd.Length == 0 ? "（无，播放器未上报）" : mediaAtEnd)}");
            Line("OK 隐私：仅 Windows 回环采集系统正在播放的声音；未申请麦克风、未录音、本自测未保存任何音频");
        }
        catch (Exception ex)
        {
            Line("EXCEPTION " + ex.GetType().Name + "：" + ex.Message);
        }
        finally
        {
            // 恢复用户原配置（不留下自动开启的采集）
            cfg.MusicReactiveEnabled = originalEnabled;
            viewModel.RefreshAllBindings();
            ApplyRuntimeSettings();
            ApplyMusicSettings();

            var report = string.Join(Environment.NewLine, lines) + Environment.NewLine;
            try { viewModel.Storage.WriteText("music-selftest.log", report); }
            catch (Exception ex) { viewModel.Log("音乐自测日志写入失败：" + ex.Message); }

            if (exitAfter)
            {
                await Task.Delay(400);
                Application.Current?.Shutdown();
            }
        }
    }

    // ===================== 动作演示（手势 / 表演 / 舞蹈） =====================

    /// <summary>播放一个手势（按钮 / 说话自动小动作 / 桌宠菜单 / 调试钩子共用）。</summary>
}
