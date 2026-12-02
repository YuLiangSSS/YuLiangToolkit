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
    private void OnInteractionHappened(object? sender, string voiceEvent)
    {
        try
        {
            var viewModel = _viewModel;
            if (viewModel is null) return;
            viewModel.Ui(() => HandleInteractionVoice(voiceEvent));
        }
        catch
        {
            // 互动事件处理失败不影响桌宠
        }
    }

    /// <summary>互动触发（不受互动语音开关影响）：按好感度套用「表情 + 前倾 + 扭动」预设。</summary>
    private void OnInteractionTriggered(object? sender, string voiceEvent)
    {
        try
        {
            var viewModel = _viewModel;
            if (viewModel is null) return;
            viewModel.Ui(() => ApplyInteractionScenarioVisuals(voiceEvent));
        }
        catch
        {
            // 互动反馈失败不影响桌宠
        }
    }

    /// <summary>
    /// 好感度驱动的互动动作：摸头（高好感 → 爱心眼 + 脸红 + 前倾）、摸裙子（脸红 + 扭扭捏捏）…
    /// 数据在 <see cref="InteractionScenarios"/>；低好感只走默认反应，不会爱心眼 / 前倾 / 扭动。
    /// </summary>
    private void ApplyInteractionScenarioVisuals(string? voiceEvent)
    {
        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null || runtime.IsLoaded != true) return;
        if (string.IsNullOrWhiteSpace(voiceEvent)) return;

        // 高好感触摸：任意部位 / 任意互动都有概率摇尾巴（尾巴没被装饰开关藏起来才摇）
        MaybeStartTailWag();

        // 中 / 高好感戳脸彩蛋：小概率做「＞＜」表情 + 说「有点痒痒的」，抢在观察 / 逗你前面
        if (TryPokeReaction(voiceEvent, speak: false)) return;

        // 摸胸（protect 热区）：抱胸动作 + 按好感分档的表情 / 台词，动作和表情到点还原
        if (TryChestReaction(voiceEvent, speak: false)) return;

        // 点额头 / 戳脸：随机触发「观察你 / 逗你」（和自然待机同两类动作）
        if (string.Equals(voiceEvent, "face_cycle", StringComparison.OrdinalIgnoreCase))
        {
            var kind = Random.Shared.Next(2) == 0
                ? ObservationScenarios.KindObserve
                : ObservationScenarios.KindTease;
            TriggerObservationScenario(kind, speak: false);
            return;
        }
        if (string.Equals(voiceEvent, "pinch", StringComparison.OrdinalIgnoreCase) &&
            Random.Shared.Next(2) == 0)
        {
            TriggerObservationScenario(ObservationScenarios.KindObserve, speak: false);
            return;
        }

        // 0.9 秒节流：抚摸拖动时别每帧重新套表情 / 重新开始扭
        var now = _clock.Elapsed;
        if (_lastInteractionVisualAt != TimeSpan.MinValue &&
            now - _lastInteractionVisualAt < TimeSpan.FromMilliseconds(900))
        {
            return;
        }

        var affection = _aiChat?.Affection.Value ?? 50.0;
        var scenario = InteractionScenarios.TryMatch(voiceEvent, affection);
        if (scenario is null) return;

        _lastInteractionVisualAt = now;
        foreach (var name in scenario.Expressions)
        {
            ApplyTemporaryInteractionExpression(name, InteractionExpressionHoldSeconds);
        }

        if (scenario.LeanForward)
        {
            // 前倾是「表情」驱动的身体前倾，必须跟其它互动表情一样到点撤掉，
            // 否则摸头 / 摸腰结束后会一直保持前倾姿势（本轮用户反馈）。
            ApplyTemporaryInteractionExpression("前倾", InteractionExpressionHoldSeconds);
        }

        if (scenario.WiggleSeconds > 0) runtime.StartShyWiggle(scenario.WiggleSeconds);

        viewModel.Log(
            $"互动预设[{scenario.Id}]：好感 {affection:0} · 表情 {string.Join("+", scenario.Expressions)}" +
            (scenario.LeanForward ? " · 前倾" : "") +
            (scenario.WiggleSeconds > 0 ? $" · 扭动 {scenario.WiggleSeconds:0.0}s" : ""));
    }

    // ===================== 高好感触摸摇尾巴 =====================

    /// <summary>
    /// 高好感触摸随机摇尾巴：任意部位 / 任意互动触发，但要求好感 ≥85 且尾巴没被装饰开关藏起来。
    /// 1.2 秒节流 + 35% 概率，避免连续摸时尾巴一直甩。
    /// </summary>
    private void MaybeStartTailWag()
    {
        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null || runtime.IsLoaded != true) return;
        if (runtime.IsTailWagging) return;

        var now = _clock.Elapsed;
        if (_lastTailWagAt != TimeSpan.MinValue &&
            now - _lastTailWagAt < TimeSpan.FromMilliseconds(1200))
        {
            return;
        }

        var affection = _aiChat?.Affection.Value ?? 50.0;
        if (!TailWag.ShouldWag(affection, runtime.IsTailVisible, Random.Shared.Next(100))) return;

        _lastTailWagAt = now;
        var seconds = 2.2 + (Random.Shared.NextDouble() * 1.0);   // 2.2~3.2 秒
        var amplitude = 6.0 + (Random.Shared.NextDouble() * 4.0); // 根部 6~10°，尾尖约 2 倍
        runtime.StartTailWag(seconds, amplitude);
        viewModel.Log($"高好感触摸：摇尾巴（{seconds:0.0}s，幅度 {amplitude:0.0}°）");
    }

    // ===================== 摸胸反应：抱胸动作 + 好感分档表情 / 台词 =====================

    /// <summary>
    /// 点击胸部（protect 热区）：播「抱胸致意」把手搭到胸口，按好感度换表情 / 台词，2.8 秒后
    /// 手势播退出动作 + 临时表情自动撤掉（不会一直卡着）。
    /// </summary>
    private bool TryChestReaction(string? voiceEvent, bool speak)
    {
        if (!string.Equals(voiceEvent, "protect", StringComparison.OrdinalIgnoreCase)) return false;

        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null || runtime.IsLoaded != true) return false;

        var affection = _aiChat?.Affection.Value ?? 50.0;
        var tier = ChestReaction.Resolve(affection);

        if (speak)
        {
            var line = ChestReaction.PickLine(tier, _lastChestLine, Random.Shared);
            if (string.IsNullOrEmpty(line)) return false;
            _lastChestLine = line;
            try { EnsureAiChat().AppendLocalPetMessage(line); } catch { /* 聊天服务没准备好就只说话 */ }
            var tone = tier.MinAffection >= 85
                ? SpeechToneCatalog.Affectionate
                : tier.MinAffection >= 30
                    ? SpeechToneCatalog.Shy
                    : SpeechToneCatalog.Angry;
            viewModel.Log($"摸胸台词（好感 {affection:0}）：{line}");
            SpeakText(line, tone, allowAutoGesture: false);
            return true;
        }

        var now = _clock.Elapsed;
        if (_lastChestReactionAt != TimeSpan.MinValue &&
            now - _lastChestReactionAt < TimeSpan.FromMilliseconds(800))
        {
            return true;
        }

        _lastChestReactionAt = now;
        foreach (var expressionName in tier.Expressions)
        {
            ApplyTemporaryInteractionExpression(expressionName, ChestReaction.DurationSeconds);
        }

        // 嘴形：高好感微笑、中 / 低好感嘴角下沉；不晃脸（抱胸动作本身已经有手势）
        runtime.StartPokeReaction(ChestReaction.DurationSeconds, swayDegrees: 0,
            tier.MouthFormTarget, tier.MouthSmileTarget);
        // 抱胸致意 = 作者原生「默认手切举手」进入 / 「举手切默认手」退出，到点自动还原
        PlayGestureTemporarily(ChestReaction.GestureId, ChestReaction.DurationSeconds);
        viewModel.Log($"摸胸反应：好感 {affection:0} → 表情 {string.Join("+", tier.Expressions)} + 抱胸动作");
        return true;
    }

    // ===================== 戳脸彩蛋：＞＜ + 「有点痒痒的」 =====================

    /// <summary>
    /// 中 / 高好感戳脸彩蛋：35% 概率做「＞＜」表情并说「有点痒痒的」。
    /// 视觉与语音是两次回调，用同一次「决定」复用结果（避免表情触发了但台词没对上）。
    /// </summary>
    private bool TryPokeReaction(string? voiceEvent, bool speak)
    {
        if (!string.Equals(voiceEvent, "face_cycle", StringComparison.OrdinalIgnoreCase)) return false;

        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null || runtime.IsLoaded != true) return false;

        var affection = _aiChat?.Affection.Value ?? 50.0;
        var now = _clock.Elapsed;
        // 同一次戳脸：视觉回调（InteractionTriggered）先做决定，语音回调（InteractionHappened）复用
        if (_pokeReactionAt == TimeSpan.MinValue || now - _pokeReactionAt > TimeSpan.FromMilliseconds(900))
        {
            _pokeReactionAt = now;
            _pokeReactionTriggered = PokeReaction.ShouldTrigger(affection, Random.Shared.Next(100));
            _pokeReactionVisualApplied = false;
            _pokeReactionSpeechDone = false;
        }

        if (!_pokeReactionTriggered) return false;

        if (speak)
        {
            if (_pokeReactionSpeechDone) return true;
            _pokeReactionSpeechDone = true;
            try { EnsureAiChat().AppendLocalPetMessage(PokeReaction.Line); } catch { /* 聊天服务没准备好就只说话 */ }
            viewModel.Log($"戳脸彩蛋：好感 {affection:0} → {PokeReaction.Line}");
            SpeakText(PokeReaction.Line, SpeechToneCatalog.Shy, allowAutoGesture: false);
            return true;
        }

        if (_pokeReactionVisualApplied) return true;
        _pokeReactionVisualApplied = true;
        ApplyTemporaryInteractionExpression(PokeReaction.ExpressionName, PokeReaction.ExpressionSeconds);
        // ＞＜ 同时做「微微笑嘴形 + 左右晃一下脸」（和表情同长，到点一起回正）
        runtime.StartPokeReaction(PokeReaction.ExpressionSeconds);
        viewModel.Log($"戳脸彩蛋：好感 {affection:0} → 表情 {PokeReaction.ExpressionName} + 晃脸微微笑");
        return true;
    }

    /// <summary>
    /// 施加一个临时互动表情（到点由运行时只撤掉这一个；用户自己开着的同一表情不会被接管）。
    /// 「前倾」「爱心眼」「脸红」「黑脸」等点击反馈都走这里，避免动作结束后残留。
    /// </summary>
    private void ApplyTemporaryInteractionExpression(string expressionName, double seconds)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;
        var expression = runtime.Expressions.FirstOrDefault(entry =>
            string.Equals(entry.Name, expressionName, StringComparison.OrdinalIgnoreCase));
        if (expression is null) return;

        runtime.ApplyExpressionTemporarily(expression, seconds);
    }

    // ===================== 观察用户 / 逗你（场景 1 / 2） =====================

    /// <summary>
    /// 触发一次「观察 / 逗你」：按好感度取台词 + 表情组合 + 程序脸（单眼瞪大 / 微眯 / 白眼 / 不满）+
    /// 歪头（随机方向）+ 身体微扭 + 眼球盯向用户方向。
    /// </summary>
    private void TriggerObservationScenario(string kind, bool speak, string? faceOverride = null)
    {
        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null || runtime.IsLoaded != true) return;

        var affection = _aiChat?.Affection.Value ?? 50.0;
        var scenario = ObservationScenarios.TryMatch(kind, affection);
        if (scenario is null) return;

        var now = _clock.Elapsed;
        if (_lastObservationAt == TimeSpan.MinValue ||
            now - _lastObservationAt >= TimeSpan.FromMilliseconds(1200))
        {
            _lastObservationAt = now;
            var expressionHold = scenario.Seconds + 0.6;
            foreach (var name in scenario.Expressions)
            {
                ApplyTemporaryInteractionExpression(name, expressionHold);
            }

            if (scenario.LeanForward)
            {
                ApplyTemporaryInteractionExpression("前倾", expressionHold);
            }

            if (scenario.RandomBlackFace && Random.Shared.Next(2) == 0)
            {
                ApplyTemporaryInteractionExpression("黑脸", expressionHold);
            }

            var facePose = !string.IsNullOrWhiteSpace(faceOverride)
                ? faceOverride!.Trim()
                : scenario.FacePoses.Length > 0
                    ? scenario.FacePoses[Random.Shared.Next(scenario.FacePoses.Length)]
                    : "好奇";
            var tiltDirection = Random.Shared.Next(2) == 0 ? -1 : 1;
            var gaze = ComputeUserGaze();
            runtime.StartObservation(
                facePose, scenario.Seconds, tiltDirection, scenario.TiltDegrees, scenario.BodyTwistDegrees,
                gaze.X, gaze.Y, scenario.LookAtUser);

            viewModel.Log(
                $"观察预设[{scenario.Id}]：好感 {affection:0} · 表情 {string.Join("+", scenario.Expressions)}" +
                (scenario.LeanForward ? " · 前倾" : "") +
                $" · 程序脸 {facePose} · 歪头 {scenario.TiltDegrees:0}° · 盯人 {scenario.LookAtUser}");
        }

        if (speak) SpeakObservationLine(scenario, viewModel);
    }

    /// <summary>说观察 / 逗你的台词（`{user}` 替换成用户称呼）。</summary>
    private void SpeakObservationLine(ObservationScenario scenario, Live2DViewModel viewModel)
    {
        if (viewModel.Cfg.PetInteractionVoiceEnabled != true) return;

        var line = ObservationScenarios.PickLine(scenario, _lastObservationLine, Random.Shared);
        if (string.IsNullOrEmpty(line)) return;
        line = line.Replace("{user}", GetUserAddress(), StringComparison.Ordinal);
        _lastObservationLine = line;

        try { EnsureAiChat().AppendLocalPetMessage(line); } catch { /* 聊天服务没准备好就只说话 */ }
        viewModel.Log($"观察台词（{scenario.Id}）：{line}");
        var tone = string.Equals(scenario.Kind, ObservationScenarios.KindTease, StringComparison.Ordinal)
            ? SpeechToneCatalog.ForInteraction("pinch")
            : SpeechToneCatalog.ForInteraction("pat_head");
        SpeakText(line, tone, allowAutoGesture: false);
    }

    /// <summary>用户称呼（自定义优先，其次预设；默认主人）。</summary>
    private string GetUserAddress()
    {
        var cfg = _viewModel?.Cfg;
        var custom = cfg?.AiAddressCustom?.Trim();
        if (!string.IsNullOrEmpty(custom)) return custom;
        var preset = cfg?.AiAddressPreset?.Trim();
        return string.IsNullOrEmpty(preset) ? "主人" : preset;
    }

    /// <summary>按桌宠在屏幕上的位置算「看向用户（屏幕中央）」的眼球方向。</summary>
    private (float X, float Y) ComputeUserGaze()
    {
        var pet = _pet;
        if (pet is not { IsVisible: true }) return (0f, 0f);
        try
        {
            var area = SystemParameters.WorkArea;
            return UserGaze.Compute(
                pet.Left, pet.Top, pet.ActualWidth, pet.ActualHeight,
                area.Left, area.Top, area.Width, area.Height);
        }
        catch
        {
            return (0f, 0f);
        }
    }

    private void HandleInteractionVoice(string? voiceEvent)
    {
        var viewModel = _viewModel;
        if (viewModel is null || string.IsNullOrWhiteSpace(voiceEvent)) return;

        _lastInteractionVoiceEvent = voiceEvent;

        if (viewModel.Cfg.PetInteractionVoiceEnabled != true) return;

        // 1.5 秒节流：连续点 / 抚摸时别把语音播成复读机
        var now = _clock.Elapsed;
        if (_lastInteractionVoiceAt != TimeSpan.MinValue &&
            now - _lastInteractionVoiceAt < TimeSpan.FromMilliseconds(1500))
        {
            return;
        }

        var affection = _aiChat?.Affection.Value ?? 50.0;
        if (TryPokeReaction(voiceEvent, speak: true))
        {
            _lastInteractionVoiceAt = now;
            return;
        }
        if (TryChestReaction(voiceEvent, speak: true))
        {
            _lastInteractionVoiceAt = now;
            return;
        }

        if (string.Equals(voiceEvent, "face_cycle", StringComparison.OrdinalIgnoreCase) ||
            (string.Equals(voiceEvent, "pinch", StringComparison.OrdinalIgnoreCase) && Random.Shared.Next(2) == 0))
        {
            var kind = string.Equals(voiceEvent, "face_cycle", StringComparison.OrdinalIgnoreCase)
                ? (Random.Shared.Next(2) == 0 ? ObservationScenarios.KindObserve : ObservationScenarios.KindTease)
                : ObservationScenarios.KindObserve;
            var observation = ObservationScenarios.TryMatch(kind, affection);
            if (observation is not null)
            {
                _lastInteractionVoiceAt = now;
                SpeakObservationLine(observation, viewModel);
                return;
            }
        }

        var scenario = InteractionScenarios.TryMatch(voiceEvent, affection);
        var line = scenario is not null
            ? InteractionScenarios.PickLine(scenario, _lastInteractionVoiceLine, Random.Shared)
            : PickInteractionVoiceLine(voiceEvent);
        if (string.IsNullOrEmpty(line)) return;

        _lastInteractionVoiceAt = now;
        _lastInteractionVoiceLine = line;
        var name = DescribeInteractionEvent(voiceEvent!);
        viewModel.Log($"桌宠互动语音（{name}，好感 {affection:0}，{(scenario is null ? "默认" : scenario.Id)}）：{line}");
        if (scenario is not null)
        {
            try { EnsureAiChat().AppendLocalPetMessage(line); } catch { /* 聊天服务没准备好就只说话 */ }
        }
        // 互动台词不再顺手随机配手势：否则会和互动自己摆的手势抢手臂（手闪一下的 bug）
        SpeakText(line, SpeechToneCatalog.ForInteraction(voiceEvent), allowAutoGesture: false);
    }

    private string PickInteractionVoiceLine(string voiceEvent)
    {
        if (!InteractionVoiceLines.TryGetValue(voiceEvent, out var lines) || lines.Length == 0)
        {
            return "";
        }
        if (lines.Length == 1) return lines[0];

        for (var i = 0; i < 6; i++)
        {
            var line = lines[Random.Shared.Next(lines.Length)];
            if (!string.Equals(line, _lastInteractionVoiceLine, StringComparison.Ordinal)) return line;
        }
        return lines[0];
    }

    /// <summary>
    /// 调试钩子（截图验收）：<c>YLT_LIVE2D_INTERACTION_DEMO=&lt;region 或 voice event&gt;</c>。
    /// 打开页面 / 桌宠后取区域中心模拟一次「按下 → 抚摸拖动 → 松开」，日志打印区域名 / 画布坐标 /
    /// 语音事件 / 是否说话；若同时给 <c>YLT_LIVE2D_INTERACTION_SHOT=&lt;png&gt;</c> 则把桌宠窗口离屏
    /// 渲染成 PNG 后退出（<b>只截桌宠窗口位图，不抓桌面</b>）。
    /// </summary>
    private void TryBeginInteractionDemo()
    {
        if (_interactionDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_INTERACTION_DEMO")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null || _runtime?.IsLoaded != true) return;
        _interactionDemoApplied = true;
        _ = RunInteractionDemoAsync(raw);
    }

    private async Task RunInteractionDemoAsync(string raw)
    {
        var viewModel = _viewModel;
        var runtime = _runtime;
        if (viewModel is null || runtime is null) return;

        var shotPath = Environment.GetEnvironmentVariable("YLT_LIVE2D_INTERACTION_SHOT")?.Trim() ?? "";
        var exitAfter = Environment.GetEnvironmentVariable("YLT_LIVE2D_INTERACTION_DEMO_EXIT") is "1" or "on" or "true"
                        || shotPath.Length > 0;

        // 先把桌宠放出来（截图 / 互动都需要桌宠窗口在渲染）
        try
        {
            if (!IsPetVisible) ShowPet();
        }
        catch (Exception ex)
        {
            viewModel.Log("互动演示：打开桌宠失败：" + ex.Message);
        }
        await Task.Delay(350);

        var region = ResolveInteractionRegion(raw, runtime);
        var regionName = raw;
        var canvasX = 0f;
        var canvasY = 0f;
        var voiceEvent = "";
        var pointerDown = false;

        // 额头 / 手 / 胸是「点按」型反应；头 / 脸 / 腰 / 腿 / 脚 / 尾巴是「抚摸 / 捏」型（需要累计移动步长）
        var tapStyle = region is InteractionRegion.Forehead or InteractionRegion.HandLeft
            or InteractionRegion.HandRight or InteractionRegion.Chest;

        var canvasWidth = 1000f;
        try { canvasWidth = Math.Max(100f, runtime.Model.CanvasWidthPixels); } catch { /* 忽略 */ }

        try
        {
            regionName = runtime.GetRegionDisplayName(region);
            if (runtime.GetRegionCenter(region, out var cx, out var cy))
            {
                canvasX = cx;
                canvasY = cy;
            }

            pointerDown = runtime.InteractionPointerDown(canvasX, canvasY);

            if (tapStyle)
            {
                // 点按：按下后快速抬起（运行时判定 tap 需要 <0.42s 且位移很小）
                await Task.Delay(90);
            }
            else
            {
                // 抚摸 / 捏脸：分几段拖动累积步长（抚摸每 3% 画布宽算一步；捏脸需要拖到 ~7% 才明显）
                var step = region is InteractionRegion.FaceLeft or InteractionRegion.FaceRight
                    ? Math.Max(40f, canvasWidth * 0.045f)
                    : Math.Max(40f, canvasWidth * 0.035f);
                for (var i = 0; i < 4; i++)
                {
                    await Task.Delay(80);
                    var dx = step * (i + 1) * 0.7f;   // 往一个方向拉开，捏脸 / 顺毛都更明显
                    try { runtime.InteractionPointerMove(canvasX + dx, canvasY + 4f); } catch { /* 忽略 */ }
                }
                await Task.Delay(200);
            }

            try { voiceEvent = runtime.LastInteractionVoiceEvent ?? ""; } catch { /* 忽略 */ }
        }
        catch (Exception ex)
        {
            viewModel.Log("互动演示按下失败：" + ex.Message);
        }

        if (tapStyle)
        {
            // 点按：抬起 → 触发反应（换表情 / 护住 / 竖食指）→ 等表情淡入后再截图
            await Task.Delay(60);
            try { runtime.InteractionPointerUp(canvasX, canvasY); } catch { /* 忽略 */ }
            await Task.Delay(550);
            try { voiceEvent = runtime.LastInteractionVoiceEvent ?? ""; } catch { /* 忽略 */ }
            if (shotPath.Length > 0) await CaptureInteractionShotAsync(shotPath, viewModel);
        }
        else
        {
            // 抚摸 / 捏脸：反应还在按住期间 → 先截图（捏脸变形最明显），再松开
            try { voiceEvent = runtime.LastInteractionVoiceEvent ?? ""; } catch { /* 忽略 */ }
            if (shotPath.Length > 0) await CaptureInteractionShotAsync(shotPath, viewModel);
            await Task.Delay(150);
            try { runtime.InteractionPointerUp(canvasX, canvasY); } catch { /* 忽略 */ }
            await Task.Delay(350);
            if (string.IsNullOrEmpty(voiceEvent))
            {
                try { voiceEvent = runtime.LastInteractionVoiceEvent ?? ""; } catch { /* 忽略 */ }
            }
        }

        await Task.Delay(150);
        viewModel.Log($"截图模式（YLT_LIVE2D_INTERACTION_DEMO）：输入={raw}，区域={regionName}，" +
                      $"画布坐标=({canvasX:0},{canvasY:0})，按下命中={pointerDown}，临时点击型={tapStyle}，" +
                      $"语音事件={(voiceEvent.Length > 0 ? voiceEvent : "（无）")}，" +
                      $"是否在说话={IsSpeaking}，语音开关={viewModel.Cfg.PetInteractionVoiceEnabled}");

        try
        {
            var interactionName = "";
            try { interactionName = runtime.LastInteractionName ?? ""; } catch { /* 忽略 */ }
            var report =
                "桌宠鼠标互动演示 / 验收记录" + Environment.NewLine +
                $"输入={raw}；区域={regionName}；画布坐标=({canvasX:0},{canvasY:0})；按下命中={pointerDown}；" +
                $"路径={(tapStyle ? "点按（tap）" : "抚摸 / 捏（pet）")}" + Environment.NewLine +
                $"LastInteractionName={(interactionName.Length > 0 ? interactionName : "（空）")}" + Environment.NewLine +
                $"LastInteractionVoiceEvent={(voiceEvent.Length > 0 ? voiceEvent : "（空）")}" + Environment.NewLine +
                $"会话挑选的台词={_lastInteractionVoiceLine ?? "（没有说话 / 语音开关关闭）"}" + Environment.NewLine +
                $"是否在说话={IsSpeaking}；语音开关={viewModel.Cfg.PetInteractionVoiceEnabled}" + Environment.NewLine +
                "说明：调试钩子模拟「按下 → 抚摸移动 / 点按 → 抬起」，只读取模型状态与媒体信息，不保存任何音频。";
            viewModel.Storage.WriteText("interaction-demo.log", report);
        }
        catch (Exception ex)
        {
            viewModel.Log("互动演示日志写入失败：" + ex.Message);
        }

        if (exitAfter)
        {
            await Task.Delay(250);
            Application.Current?.Shutdown();
        }
    }

    /// <summary>互动演示截图：只把桌宠窗口离屏渲染成 PNG（不抓桌面 / 不包含其他窗口）。</summary>
    private async Task CaptureInteractionShotAsync(string path, Live2DViewModel viewModel)
    {
        try
        {
            await Task.Delay(120);
            if (_pet is { IsVisible: true } pet)
            {
                var bitmap = pet.RenderWindowBitmap();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                await using var stream = File.Create(path);
                encoder.Save(stream);
                viewModel.Log($"互动演示截图已保存：{path}（{bitmap.PixelWidth}×{bitmap.PixelHeight}，仅桌宠窗口离屏位图）");
            }
            else
            {
                viewModel.Log("互动演示截图失败：桌宠窗口没打开");
            }
        }
        catch (Exception ex)
        {
            viewModel.Log("互动演示截图失败：" + ex.Message);
        }
    }

    /// <summary>把调试输入（region 英文 / 中文 / voice event）映射成 <see cref="InteractionRegion"/>。</summary>
    private static InteractionRegion ResolveInteractionRegion(string raw, ModelRuntime runtime)
    {
        try
        {
            if (Enum.TryParse<InteractionRegion>(raw, ignoreCase: true, out var parsed) && parsed != InteractionRegion.None)
            {
                return parsed;
            }
        }
        catch
        {
            // 运行时还没实现枚举：走下面的字符串映射
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "pat_head" or "摸头" => InteractionRegion.Head,
            "face_cycle" or "爱心眼" or "换表情" => InteractionRegion.Forehead,
            "pinch" or "捏脸" => InteractionRegion.FaceLeft,
            "tickle" or "挠痒" or "摸腰" => InteractionRegion.Waist,
            "protect" or "护住" or "摸胸" => InteractionRegion.Chest,
            "hand" or "点手" => InteractionRegion.HandRight,
            "skirt" or "裙子" => InteractionRegion.Skirt,
            "legs" or "腿" => InteractionRegion.Legs,
            "feet" or "脚" => InteractionRegion.Feet,
            "tail" or "尾巴" => InteractionRegion.Tail,
            _ => InteractionRegion.Head,
        };
    }

    // ===================== 开发调试：动作 / 语音 / 气泡截图 =====================

    /// <summary>调试钩子：<c>YLT_LIVE2D_GESTURE_DEMO</c> / <c>PERFORMANCE_DEMO</c> / <c>DANCE_DEMO</c> 自动播一个动作（截图验收用）。</summary>
}
