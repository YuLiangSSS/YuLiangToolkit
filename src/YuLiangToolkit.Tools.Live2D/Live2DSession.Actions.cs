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
    public void PlayGesture(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            _viewModel?.Log("模型还没加载，无法播放手势：" + id);
            return;
        }

        try
        {
            runtime.PlayGesture(id.Trim());
            _viewModel?.Log("播放手势：" + id.Trim());
        }
        catch (Exception ex)
        {
            _viewModel?.Log("播放手势失败：" + ex.Message);
        }
    }

    /// <summary>停止当前手势（播作者退出动作回正）。</summary>
    public void StopGesture()
    {
        try { _runtime?.StopGesture(); }
        catch (Exception ex) { _viewModel?.Log("停止手势失败：" + ex.Message); }
    }

    /// <summary>
    /// 播放一个手势，摆好姿势后保持 <paramref name="seconds"/> 秒，再自动播作者退出动作还原
    /// （手势按钮 / 随机姿势 / 摸胸动作共用）。
    /// <para>计时在运行时里跟帧走，且从 enter 播完 / 参数淡入完成之后才开始：
    /// 不会把「抬手的过程」算进保持时间，也不会因为窗口卡顿 / 切页面产生一个迟到的后台计时器。</para>
    /// </summary>
    public void PlayGestureTemporarily(string id, double seconds = 3.0)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            _viewModel?.Log("模型还没加载，无法播放手势：" + id);
            return;
        }

        try
        {
            var holdSeconds = Math.Clamp(seconds, 0.5, 15.0);
            runtime.PlayGesture(id.Trim(), holdSeconds);
            _viewModel?.Log($"播放手势：{id.Trim()}（保持 {holdSeconds:0.#} 秒后自动还原）");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("播放手势失败：" + ex.Message);
        }
    }

    /// <summary>播放一个表演。</summary>
    public void PlayPerformance(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            _viewModel?.Log("模型还没加载，无法播放表演：" + id);
            return;
        }

        try
        {
            runtime.PlayPerformance(id.Trim());
            _viewModel?.Log("播放表演：" + id.Trim());
        }
        catch (Exception ex)
        {
            _viewModel?.Log("播放表演失败：" + ex.Message);
        }
    }

    /// <summary>开始跳舞。</summary>
    public void StartDance(string mode, double speed)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        try
        {
            runtime.StartDance(mode, Math.Clamp(speed, 0.5, 2.0));
            _viewModel?.Log($"开始跳舞：{mode}（速度 {speed:0.00}x）");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("开始跳舞失败：" + ex.Message);
        }
    }

    /// <summary>停止跳舞。</summary>
    public void StopDance()
    {
        try
        {
            _runtime?.StopDance();
            _viewModel?.Log("停止跳舞");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("停止跳舞失败：" + ex.Message);
        }
    }

    /// <summary>停止所有演示（手势 / 表演 / 舞蹈 / 摇晃演示），把参数交还手动控制。</summary>
    public void StopAllDemos()
    {
        try
        {
            _runtime?.StopAllDemos();
            _viewModel?.Log("停止所有演示（手势 / 表演 / 舞蹈 / 摇晃）");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("停止所有演示失败：" + ex.Message);
        }
    }

    /// <summary>随机播一个手势或表演（「🎲 随机动作」/ 桌宠菜单；手势保持约 2.5 秒后自动还原）。</summary>
    public void RandomAction()
    {
        if (Random.Shared.Next(2) == 0) PlayRandomGesture(autoRestoreAfterHoldSeconds: 2.5);
        else PlayRandomPerformance();
    }

    /// <summary>
    /// 随机换一个姿势（手势）。
    /// <paramref name="autoRestoreAfterHoldSeconds"/> 大于 0 = 用户主动点的随机姿势，摆好后自动还原；
    /// 语音自动配的小动作传 0，保持到这句话说完（由说话链路在 finally 里收手）。
    /// </summary>
    public void PlayRandomGesture(double autoRestoreAfterHoldSeconds = 0)
    {
        // 已经有手势在播时不要硬切：硬切会让手「闪一下掉下去再抬起来」（用户反馈的卡顿）。
        if (_runtime?.ActiveGesture is not null) return;
        var gestures = _viewModel?.GestureActions;
        var id = gestures is { Count: > 0 }
            ? gestures[Random.Shared.Next(gestures.Count)].Id
            : "抱胸致意";
        if (autoRestoreAfterHoldSeconds > 0) PlayGestureTemporarily(id, autoRestoreAfterHoldSeconds);
        else PlayGesture(id);
        _viewModel?.SetStatus(autoRestoreAfterHoldSeconds > 0
            ? $"随机手势：{id}（{autoRestoreAfterHoldSeconds:0.#} 秒后还原）"
            : "随机手势：" + id);
    }

    /// <summary>随机表演。</summary>
    public void PlayRandomPerformance()
    {
        var performances = _viewModel?.Performances;
        var id = performances is { Count: > 0 }
            ? performances[Random.Shared.Next(performances.Count)].Id
            : "元气早安";
        PlayPerformance(id);
        _viewModel?.SetStatus("随机表演：" + id);
    }

    /// <summary>随机跳一段（seconds 秒后自动停；桌宠菜单「跳个舞」用 3 秒）。</summary>
    public void PlayRandomDance(double seconds)
    {
        var modes = _viewModel?.DanceModeOptions;
        var mode = modes is { Count: > 0 }
            ? modes[Random.Shared.Next(modes.Count)].Value
            : "左右摇摆";
        var speed = Math.Clamp(_viewModel?.DanceSpeed ?? 1.0, 0.5, 2.0);
        StartDance(mode, speed);
        _viewModel?.SetStatus($"跳个舞：{mode}（{seconds:0.#} 秒）");

        var duration = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 10));
        _ = Task.Delay(duration).ContinueWith(_ =>
        {
            try
            {
                _viewModel?.Ui(() =>
                {
                    try { _runtime?.StopDance(); } catch { /* 忽略 */ }
                });
            }
            catch { /* 忽略 */ }
        }, TaskScheduler.Default);
    }

    // ===================== 说话 / 轻对话 / 聊天气泡（Windows 自带 TTS） =====================

    /// <summary>
    /// 说一句话：先合成，**真正开始播放的那一刻**才显示气泡 + 配小动作，保证声音 / 口型 / 气泡同时出现。
    /// 说话期间帧循环同步 <c>runtime.SpeechMouthOpen</c>。
    /// </summary>
    /// <param name="text">要说的文本（超过 120 字截断）。</param>
    /// <param name="tone">
    /// 语气覆盖（情感风格 / 语速 / 音调 / 音量 / 感叹后停顿）；null = 保持全局设置。
    /// 互动 / 投喂 / AI 回复都会带自己的语气，见 <see cref="SpeechToneCatalog"/>。
    /// </param>
    /// <param name="allowAutoGesture">
    /// 说话时能不能顺手随机配个小动作。互动 / 投喂 / 饥饿台词传 false —— 否则会和互动自己摆的手势
    /// 抢手臂，出现「手闪一下掉下去又抬起来」的卡顿（用户反馈的 bug）。
    /// </param>
}
