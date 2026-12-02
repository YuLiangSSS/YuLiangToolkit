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
    public void PlayMotion(MotionEntry motion, bool? loop = null, double? fadeSeconds = null)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;
        var fade = Math.Clamp(fadeSeconds ?? _viewModel?.Cfg.MotionFadeSeconds ?? 0.3, 0, 2);
        try
        {
            runtime.PlayMotion(motion, loop, fade);
            _viewModel?.Log($"播放动作：{motion.Name}（{motion.Duration:0.0}s，{(loop ?? motion.Loop ? "循环" : "单次")}，淡入 {fade:0.00}s）");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("播放动作失败：" + ex.Message);
        }
    }

    /// <summary>停止当前动作。</summary>
    public void StopMotion()
    {
        try
        {
            _runtime?.StopMotion();
            _viewModel?.Log("已停止动作");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("停止动作失败：" + ex.Message);
        }
    }

    /// <summary>施加表情（多个表情可叠加；淡入时长取配置）。</summary>
    public void ApplyExpression(ExpressionEntry expression, double fadeSeconds)
    {
        try { _runtime?.ApplyExpression(expression, Math.Max(0, fadeSeconds)); }
        catch (Exception ex) { _viewModel?.Log("施加表情失败：" + ex.Message); }
    }

    /// <summary>施加临时表情（到点自动移除；桌宠双击随机表情等彩蛋用）。</summary>
    public void ApplyExpressionTemporarily(ExpressionEntry expression, double holdSeconds, double fadeSeconds = 0.25)
    {
        try { _runtime?.ApplyExpressionTemporarily(expression, holdSeconds, fadeSeconds); }
        catch (Exception ex) { _viewModel?.Log("施加临时表情失败：" + ex.Message); }
    }

    /// <summary>清除全部表情（淡出时长取配置）。</summary>
    public void ClearExpressions(double fadeSeconds)
    {
        try { _runtime?.ClearExpressions(Math.Max(0, fadeSeconds)); }
        catch (Exception ex) { _viewModel?.Log("清除表情失败：" + ex.Message); }
    }

    /// <summary>只移除一个表情（多选叠加时取消其中一项，其它表情继续）。</summary>
    public void RemoveExpression(ExpressionEntry expression, double fadeSeconds)
    {
        try { _runtime?.RemoveExpression(expression, Math.Max(0, fadeSeconds)); }
        catch (Exception ex) { _viewModel?.Log("取消表情失败：" + ex.Message); }
    }

    /// <summary>当前生效（含淡出中）的表情个数。</summary>
    public int ActiveExpressionCount => _runtime?.ActiveExpressionCount ?? 0;

    /// <summary>把所有参数 / 部件恢复默认（同时停掉动作与表情）。</summary>
    public void ResetAll()
    {
        try
        {
            _runtime?.ResetParameters();
            _viewModel?.Log("已重置全部参数与部件");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("重置失败：" + ex.Message);
        }
    }

    // ===================== 眼睛跟随 =====================

    /// <summary>页面预览里的鼠标位置（画布像素坐标）：页面活着时由页面优先控制眼神。</summary>
    public void SetPageEyeTarget(float canvasX, float canvasY)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;
        _lastPageEyeTime = DateTime.UtcNow;
        try { runtime.SetEyeTrackingTarget(canvasX, canvasY); } catch { /* 忽略 */ }
    }

    /// <summary>鼠标离开预览区：交回给桌宠（桌宠没开就是回正）。</summary>
    public void ClearPageEyeTarget()
    {
        _lastPageEyeTime = DateTime.MinValue;
        try { _runtime?.ClearEyeTrackingTarget(); } catch { /* 忽略 */ }
    }

    /// <summary>页面最近是否还在控制眼神（桌宠据此决定要不要抢）。</summary>
    public bool PageOwnsEyeTracking => (DateTime.UtcNow - _lastPageEyeTime).TotalMilliseconds < 400;

    /// <summary>桌宠用全局鼠标位置控制眼神（画布像素坐标）。</summary>
    public void SetPetEyeTarget(float canvasX, float canvasY)
    {
        if (PageOwnsEyeTracking) return;
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;
        try { runtime.SetEyeTrackingTarget(canvasX, canvasY); } catch { /* 忽略 */ }
    }

    /// <summary>桌宠不再控制眼神（眼控关掉 / 鼠标取不到 / 桌宠关闭）：回正，别留旧目标。</summary>
    public void ClearPetEyeTarget()
    {
        if (PageOwnsEyeTracking) return;   // 页面正在控制时别抢
        try { _runtime?.ClearEyeTrackingTarget(); } catch { /* 忽略 */ }
    }

    // ===================== 摄像头面部动捕 =====================

    /// <summary>
    /// 按配置让动捕数据源对齐目标状态：该开就开、该关就关、设置变了就整源重建。
    /// <para>可快速连续调用：内部按 revision + 信号量串行，只有最后一次请求真正落地（避免连点开关时
    /// 反复开关摄像头）。启动 / 停止 / 重建都在 UI 线程上下文继续执行，失败只记 <see cref="MocapStartError"/>
    /// 和日志，不会让程序崩。</para>
    /// </summary>
    public void ApplyMocapSettings()
    {
        if (_shutdown) return;
        _ = ReconcileMocapAsync();
    }

    private async Task ReconcileMocapAsync()
    {
        var revision = Interlocked.Increment(ref _mocapRevision);
        try { await _mocapGate.WaitAsync(); }
        catch (ObjectDisposedException) { return; }

        try
        {
            if (_shutdown || revision != Volatile.Read(ref _mocapRevision)) return;

            var cfg = _viewModel?.Cfg;
            if (cfg is null)
            {
                await StopMocapAsync();
                AssignMocapToRuntime();
                RaiseMocapStateChanged();
                return;
            }

            // 截图 / 桌宠截图模式绝不开摄像头（隐私：截图流程里不弹摄像头权限、不采集画面）
            var wantRunning = cfg.MocapEnabled && IsPageOrPetVisible && !IsDebugShotMode;
            var settings = MocapSettings.FromConfig(cfg);

            // 设置变了（摄像头 / 镜像 / 帧率 / 平滑 / 预览 / 中性位校准）：旧源释放，按新设置重建
            if (_mocap is not null && !MocapSettingsEqual(_mocapAppliedSettings, settings))
            {
                await DisposeMocapAsync();
            }

            if (!wantRunning)
            {
                await StopMocapAsync();
                RaiseMocapStateChanged();
                return;
            }

            if (_mocap is null)
            {
                _mocap = new MocapCameraSource(settings);
                _mocapAppliedSettings = settings;
                _mocap.StateChanged += OnMocapStateChanged;
                _mocapStartError = null;
                _lastLoggedMocapError = null;
                AssignMocapToRuntime();
                _viewModel?.Log($"动捕：准备打开摄像头（{DescribeMocapCamera(settings)}）");
            }

            if (revision != Volatile.Read(ref _mocapRevision))
            {
                RaiseMocapStateChanged();
                return;   // 排队期间配置又变了：交给最后一次
            }

            if (!_mocap.IsRunning)
            {
                var watch = Stopwatch.StartNew();
                var started = await _mocap.StartAsync();
                watch.Stop();
                if (revision != Volatile.Read(ref _mocapRevision))
                {
                    RaiseMocapStateChanged();
                    return;
                }

                if (started)
                {
                    _mocapStartError = null;
                    var frame = _mocap.FrameSize;
                    _viewModel?.Log($"动捕已启动：{DescribeMocapCamera(settings)}（{settings.Fps} fps 上限，" +
                                    $"预览{(settings.EnablePreview ? "开" : "关")}，画面 {frame.Width}×{frame.Height}，" +
                                    $"启动耗时 {watch.ElapsedMilliseconds} ms）");
                }
                else
                {
                    _mocapStartError = _mocap.LastError ?? "启动失败（没有可用摄像头 / 权限被拒 / 被其它程序占用）";
                    _viewModel?.Log("动捕启动失败：" + _mocapStartError);
                }
            }

            AssignMocapToRuntime();
            RaiseMocapStateChanged();
        }
        catch (Exception ex)
        {
            _mocapStartError = ex.Message;
            _viewModel?.Log("动捕异常：" + ex.Message);
            RaiseMocapStateChanged();
        }
        finally
        {
            try { _mocapGate.Release(); } catch { /* 已释放 */ }
        }
    }

    /// <summary>把数据源交给模型运行时（运行时只依赖 IMocapProvider 接口读结果）。</summary>
    private void AssignMocapToRuntime()
    {
        var runtime = _runtime;
        if (runtime is null) return;
        try { runtime.Mocap = _mocap; } catch { /* 模型还没加载完 */ }
    }

    /// <summary>停止采集（窗口关掉 / 动捕关掉时；数据源保留，下次可快速重启）。</summary>
    private async Task StopMocapAsync()
    {
        var source = _mocap;
        if (source is null) return;
        if (!source.IsRunning) { AssignMocapToRuntime(); return; }

        try { await source.StopAsync(); }
        catch (Exception ex) { _viewModel?.Log("动捕停止失败：" + ex.Message); }
        AssignMocapToRuntime();
    }

    /// <summary>释放当前数据源（换摄像头 / 换设置时；之后按需重建）。</summary>
    private async Task DisposeMocapAsync()
    {
        var source = _mocap;
        _mocap = null;
        _mocapAppliedSettings = null;
        if (source is null) return;

        try { source.StateChanged -= OnMocapStateChanged; } catch { /* 忽略 */ }
        try { await source.StopAsync(); } catch { /* 忽略 */ }
        try { source.Dispose(); } catch { /* 忽略 */ }
        AssignMocapToRuntime();
    }

    /// <summary>程序退出 / 主窗口关闭时的同步释放（不能再 await）。</summary>
    private void DisposeMocapBlocking()
    {
        var source = _mocap;
        _mocap = null;
        _mocapAppliedSettings = null;
        if (source is null) return;

        try { source.StateChanged -= OnMocapStateChanged; } catch { /* 忽略 */ }
        try { source.Dispose(); } catch { /* 忽略 */ }   // Dispose 内部会同步 Stop
        AssignMocapToRuntime();
    }

    private void OnMocapStateChanged(object? sender, EventArgs e)
    {
        var error = _mocap?.LastError;
        if (!string.IsNullOrEmpty(error) && !string.Equals(error, _lastLoggedMocapError, StringComparison.Ordinal))
        {
            _lastLoggedMocapError = error;
            _viewModel?.Log("动捕状态：" + error);
        }
        _viewModel?.Ui(RaiseMocapStateChanged);
    }

    private void RaiseMocapStateChanged()
    {
        try { MocapStateChanged?.Invoke(this, EventArgs.Empty); } catch { /* 订阅方异常不影响采集 */ }
    }

    private static bool MocapSettingsEqual(MocapSettings? left, MocapSettings? right)
    {
        if (left is null || right is null) return ReferenceEquals(left, right);
        return string.Equals(left.CameraId, right.CameraId, StringComparison.Ordinal)
               && string.Equals(left.CameraName, right.CameraName, StringComparison.Ordinal)
               && left.Mirror == right.Mirror
               && left.Fps == right.Fps
               && left.EnablePreview == right.EnablePreview
               && Math.Abs(left.Smoothing - right.Smoothing) < 0.0001
               && Math.Abs(left.NeutralFaceX - right.NeutralFaceX) < 0.0001
               && Math.Abs(left.NeutralFaceY - right.NeutralFaceY) < 0.0001;
    }

    private static string DescribeMocapCamera(MocapSettings settings)
        => string.IsNullOrWhiteSpace(settings.CameraName)
            ? (string.IsNullOrWhiteSpace(settings.CameraId) ? "自动选择（第一个摄像头）" : settings.CameraId)
            : settings.CameraName;

    /// <summary>重新校准表情（眨眼 / 张嘴的自动基准清零；换环境 / 光线后调）。</summary>
    public void ResetMocapCalibration()
    {
        try
        {
            _mocap?.ResetCalibration();
        }
        catch (Exception ex)
        {
            _viewModel?.Log("重新校准表情失败：" + ex.Message);
            return;
        }

        _viewModel?.Log("动捕：已重新校准表情（眨眼 / 张嘴的自动基准清零）");
        _viewModel?.SetStatus("动捕：表情基准已重新校准");
    }

    /// <summary>
    /// 校准中性位：把当前「有脸」时的脸中心位置写成新的 0 度参考
    /// （换座位 / 换摄像头后「正前方」不对时用）。
    /// </summary>
    public void CalibrateMocapNeutralPosition()
    {
        var cfg = _viewModel?.Cfg;
        if (cfg is null) return;

        var latest = _mocap?.Latest;
        if (latest is not { HasFace: true })
        {
            _viewModel?.Log("校准中性位失败：动捕还没检测到人脸（先把脸放到画面中央、保持正面朝前）");
            _viewModel?.SetStatus("校准中性位：还没检测到人脸");
            return;
        }

        cfg.MocapNeutralFaceX = Math.Clamp(latest.FaceX, 0.05, 0.95);
        cfg.MocapNeutralFaceY = Math.Clamp(latest.FaceY, 0.05, 0.95);
        _viewModel?.Log($"动捕：中性位已校准到画面 ({cfg.MocapNeutralFaceX:0.000}, {cfg.MocapNeutralFaceY:0.000})" +
                        "，数据源会按新基准重建");
        _viewModel?.SetStatus("动捕：中性位已校准");
        ApplyMocapSettings();   // 中性位变了 → 重建数据源
    }

    // ===================== 身体晃动测试 =====================

    /// <summary>「摇一摇」：让运行时按当前模式 / 幅度 / 速度临时晃 N 秒（默认 3 秒）。</summary>
}
