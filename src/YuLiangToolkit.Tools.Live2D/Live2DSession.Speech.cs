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
    public void SpeakText(string text, SpeechTone? tone = null, bool allowAutoGesture = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        text = text.Trim();
        if (text.Length > 120) text = text[..120];

        _viewModel?.Log("说话：" + text + (tone?.HasStyle == true ? $"［语气 {tone.Style}］" : ""));
        _ = SpeakAsyncCore(text, null, tone, allowAutoGesture);
    }

    /// <summary>停止说话（气泡稍后隐藏）。</summary>
    public void StopSpeaking()
    {
        try
        {
            _tts?.Stop();
        }
        catch (Exception ex)
        {
            _viewModel?.Log("停止说话失败：" + ex.Message);
        }

        _viewModel?.Log("停止说话");
        HideBubbleSoon();
        RaiseSpeechStateChanged();
    }

    /// <summary>随机说一句（桌宠菜单「说句话」/ 空闲自言自语）。</summary>
    public void SpeakRandomLine()
    {
        var line = Live2DViewModel.PickRandomSpeechLine();
        if (!string.IsNullOrWhiteSpace(line)) SpeakText(line, SpeechToneCatalog.ForIdle());
    }

    /// <summary>把语音相关配置推给 <see cref="TtsService"/>（还没创建时只记着，第一次说话时应用）。</summary>
    public void ApplySpeechSettings()
    {
        var cfg = _viewModel?.Cfg;
        var tts = _tts;
        if (cfg is null || tts is null) return;

        try
        {
            // 关掉语音立刻收声：Stop() 同时递增 generation，连「还在合成、尚未播放」的那句也会作废，
            // 不会出现关了开关后过几秒突然念出来。
            if (!cfg.SpeechEnabled) tts.Stop();

            tts.VoiceId = cfg.SpeechVoiceId ?? "";
            tts.Rate = Math.Clamp(cfg.SpeechRate, 0.6, 1.6);
            tts.PitchPercent = Math.Clamp(cfg.SpeechPitchPercent, -20, 40);
            tts.Volume = Math.Clamp(cfg.SpeechVolume, 0, 1);
        }
        catch (Exception ex)
        {
            _viewModel?.Log("应用语音设置失败：" + ex.Message);
        }
    }

    private TtsService? EnsureSpeech()
    {
        if (_tts is not null) return _tts;

        try
        {
            _tts = new TtsService();
            _tts.StateChanged += OnTtsStateChanged;
            ApplySpeechSettings();
        }
        catch (Exception ex)
        {
            _viewModel?.Log("语音初始化失败：" + ex.Message);
            _tts = null;
        }

        return _tts;
    }

    private async Task SpeakAsyncCore(string text, string? gestureId = null, SpeechTone? tone = null,
        bool allowAutoGesture = true)
    {
        // 语音总开关关闭：只走气泡，不初始化 TTS、不合成、不联网，也不驱动嘴型 / 手势。
        if (_viewModel?.Cfg.SpeechEnabled == false)
        {
            ShowSilentBubble(text);
            return;
        }

        _lastSilentBubbleText = null;
        var tts = EnsureSpeech();
        if (tts is null)
        {
            RaiseSpeechStateChanged();
            return;
        }

        ApplySpeechSettings();
        var runtimeBeforeSpeech = _runtime;
        var gestureBeforeSpeech = runtimeBeforeSpeech?.ActiveGesture;
        string? startedGesture = null;
        try
        {
            // 关键：onPlaybackStarted 在「音频真正开始播放」的一瞬间回调，
            // 气泡与小动作在这里才出现 → 声音 / 口型 / 气泡三者同步。
            var ok = await tts.SpeakAsync(text, tone, () =>
            {
                ShowBubble(text);
                // AI 回复自带动作标签时优先摆那个手势；否则按配置随机配一个小动作
                if (!string.IsNullOrWhiteSpace(gestureId)) PlayGesture(gestureId);
                else if (allowAutoGesture && _viewModel?.Cfg.SpeechAutoGesture == true) PlayRandomGesture();

                // 记录这次说话新摆出来的手势（含随机小动作）：说完要播退出动作回正，
                // 不能只处理显式 gestureId，否则「自动聊天随机到竖食指」会一直卡着。
                try
                {
                    var active = _runtime?.ActiveGesture;
                    if (!string.IsNullOrEmpty(active) &&
                        !string.Equals(active, gestureBeforeSpeech, StringComparison.Ordinal))
                    {
                        startedGesture = active;
                    }
                }
                catch { /* 忽略 */ }

                RaiseSpeechStateChanged();
            });
            if (!ok)
            {
                var error = tts.LastError;
                if (!string.IsNullOrWhiteSpace(error) && !string.Equals(error, _lastLoggedSpeechError, StringComparison.Ordinal))
                {
                    _lastLoggedSpeechError = error;
                    _viewModel?.Log("语音播放失败：" + error);
                }
            }
        }
        catch (Exception ex)
        {
            _viewModel?.Log("语音播放异常：" + ex.Message);
        }
        finally
        {
            // 说话时新摆出来的手势（显式或随机）：说完播「退出动作」回正，避免竖食指 / 举手一直卡住。
            if (startedGesture is not null)
            {
                try
                {
                    var runtime = _runtime;
                    if (runtime is not null && string.Equals(runtime.ActiveGesture, startedGesture, StringComparison.Ordinal))
                        runtime.StopGesture();
                }
                catch { /* 手势退出失败不影响说话 */ }
            }

            RaiseSpeechStateChanged();
            HideBubbleSoon();
        }
    }

    private void OnTtsStateChanged(object? sender, EventArgs e)
    {
        var error = _tts?.LastError;
        if (!string.IsNullOrWhiteSpace(error) && !string.Equals(error, _lastLoggedSpeechError, StringComparison.Ordinal))
        {
            _lastLoggedSpeechError = error;
            _viewModel?.Log("语音状态：" + error);
        }
        try { _viewModel?.Ui(RaiseSpeechStateChanged); } catch { /* 忽略 */ }
    }

    private void RaiseSpeechStateChanged()
    {
        try { SpeechStateChanged?.Invoke(this, EventArgs.Empty); } catch { /* 订阅方异常不影响说话 */ }
    }

    /// <summary>
    /// 语音关闭时的「说话」：只弹气泡，不初始化 TTS、不合成、不联网、不动嘴型。
    /// 气泡停留时间按文本长度估算（约 2.8~8 秒），比有声时更久，方便安静阅读。
    /// </summary>
    private void ShowSilentBubble(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _lastSilentBubbleText = text;
        _viewModel?.Log("语音已关闭，仅显示气泡：" + text);
        try
        {
            ShowBubble(text);
            var seconds = Math.Clamp(2.8 + (text.Length * 0.08), 2.8, 8.0);
            HideBubbleAfter(TimeSpan.FromSeconds(seconds));
        }
        catch (Exception ex)
        {
            _viewModel?.Log("聊天气泡显示失败：" + ex.Message);
        }

        RaiseSpeechStateChanged();
    }

    /// <summary>显示聊天气泡（只有桌宠可见时才显示；位置每帧跟随）。</summary>
    private void ShowBubble(string text)
    {
        var viewModel = _viewModel;
        if (viewModel?.Cfg.SpeechBubbleEnabled != true) return;
        if (_pet is not { IsVisible: true }) return;

        // 新气泡出现时取消上一条的隐藏计时：否则「先弹纯文字气泡、马上又有声说话」时，
        // 旧计时器会在新气泡中途把它关掉。
        try { _bubbleHideCts?.Cancel(); } catch { /* 忽略 */ }

        try
        {
            var bubble = EnsureBubble();
            if (bubble is null) return;
            bubble.ShowBubble(text);
            UpdateBubblePosition();
        }
        catch (Exception ex)
        {
            viewModel?.Log("聊天气泡显示失败：" + ex.Message);
        }
    }

    private SpeechBubbleWindow? EnsureBubble()
    {
        if (_bubble is { IsLoaded: true }) return _bubble;

        try
        {
            _bubble = new SpeechBubbleWindow();
            _bubble.Closed += (_, _) => _bubble = null;
        }
        catch (Exception ex)
        {
            _viewModel?.Log("聊天气泡窗口创建失败：" + ex.Message);
            _bubble = null;
        }

        return _bubble;
    }

    private void HideBubble()
    {
        try { _bubble?.HideBubble(); } catch { /* 忽略 */ }
    }

    /// <summary>说话结束后约 1.5 秒隐藏气泡（中途又开始说就取消隐藏）。</summary>
    private void HideBubbleSoon() => HideBubbleAfter(TimeSpan.FromSeconds(1.5));

    /// <summary>延迟隐藏气泡；新的说话 / 新的气泡会取消上一次的隐藏计时。</summary>
    private async void HideBubbleAfter(TimeSpan delay)
    {
        try
        {
            _bubbleHideCts?.Cancel();
        }
        catch { /* 忽略 */ }

        var cts = new CancellationTokenSource();
        _bubbleHideCts = cts;
        try
        {
            await Task.Delay(delay, cts.Token);
            if (!IsSpeaking) HideBubble();
        }
        catch (TaskCanceledException)
        {
            // 又开始说话了：保留气泡
        }
        catch (Exception)
        {
            // 忽略
        }
        finally
        {
            if (ReferenceEquals(_bubbleHideCts, cts)) _bubbleHideCts = null;
            cts.Dispose();
        }
    }

    /// <summary>每帧更新气泡位置（跟随桌宠拖动 / 缩放 / 多屏）。</summary>
    private void UpdateBubblePosition()
    {
        var bubble = _bubble;
        if (bubble is null || !bubble.IsBubbleVisible) return;

        var pet = _pet;
        if (pet is not { IsVisible: true })
        {
            HideBubble();
            return;
        }

        try
        {
            bubble.PlaceAbove(new Rect(pet.Left, pet.Top, pet.ActualWidth, pet.ActualHeight));
        }
        catch
        {
            // 窗口正在切换：忽略
        }
    }

    /// <summary>把说话状态同步给运行时（嘴型由运行时驱动 ParamMouthOpenY；音频线程只写字段）。</summary>
    private void SyncSpeechToRuntime(ModelRuntime runtime)
    {
        try
        {
            runtime.SpeechActive = IsSpeaking;
            runtime.SpeechMouthOpen = (float)SpeechMouthOpen;
        }
        catch
        {
            // 运行时还没实现语音字段：忽略
        }
    }

    /// <summary>空闲随机自言自语：页面 / 桌宠可见、没在说话、没在放音乐时，约 60~120 秒说一句。</summary>
    private void TryIdleChatter()
    {
        var viewModel = _viewModel;
        if (viewModel?.Cfg.SpeechIdleChatterEnabled != true) return;
        if (!IsPageOrPetVisible || IsSpeaking) return;
        if (_music?.IsRunning == true) return;
        // 开了 AI 主动搭话 / 聊天窗开着：交给 AI 那边开口，避免两条链路抢着说话
        if (viewModel.Cfg.AiProactiveEnabled || IsAiChatWindowVisible) return;
        if (_clock.Elapsed < _idleChatterNextAt) return;

        _idleChatterNextAt = _clock.Elapsed + TimeSpan.FromSeconds(Random.Shared.Next(60, 120));

        // 自然时也会突然凑近「观察你」或「逗你」：35% 观察 / 25% 逗你 / 40% 普通自言自语
        var roll = Random.Shared.Next(100);
        if (roll < 35)
        {
            TriggerObservationScenario(ObservationScenarios.KindObserve, speak: true);
            return;
        }
        if (roll < 60)
        {
            TriggerObservationScenario(ObservationScenarios.KindTease, speak: true);
            return;
        }

        SpeakRandomLine();
    }

    private void DisposeSpeechBlocking()
    {
        try { _bubbleHideCts?.Cancel(); } catch { /* 忽略 */ }
        _bubbleHideCts = null;

        try
        {
            _bubble?.HideBubble();
            _bubble?.Close();
        }
        catch { /* 忽略 */ }
        _bubble = null;

        try
        {
            if (_tts is not null)
            {
                _tts.StateChanged -= OnTtsStateChanged;
                _tts.Dispose();
            }
        }
        catch { /* 退出流程忽略 */ }
        _tts = null;
    }

    // ===================== AI 聊天 · 好感度（DeepSeek） =====================
    //
    // 数据流：
    //   聊天窗输入 → AiChatService.SendUserMessageAsync → DeepSeek（思考默认关、160 token、只带最近几轮）
    //   → 解析 JSON（r/e/a/d）→ 好感度引擎涨跌 → ReplyReady
    //   → 会话：换表情 / 鼓嘴 + 动作手势 + TTS（声音 / 口型 / 头顶气泡同时出现）+ 聊天窗消息
    //
    // 主动说话：AiChatService.TickSchedule 由这里 2 秒一次的 DispatcherTimer 驱动（页面 / 桌宠 / 聊天窗有人看着时）；
    // 久未回复撒娇 / 定时搭话都由服务内部节流（最小间隔、连续提醒次数上限、不打断正在回复的请求）。

    /// <summary>懒创建 AI 聊天服务（配置回调都是「现读」，改设置立刻生效）。</summary>
}
