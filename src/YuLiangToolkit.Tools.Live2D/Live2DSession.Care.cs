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
    // ---------- 养成：内部实现 ----------

    /// <summary>懒创建养成服务（配置回调现读）。</summary>
    private PetCareService EnsureCare()
    {
        if (_care is not null) return _care;

        var vm = EnsureViewModel();
        var service = new PetCareService(new PetCareServiceOptions
        {
            Storage = vm.Storage,
            Settings = BuildCareSettings,
            Log = message => _viewModel?.Log(message),
            Notice = OnCareNotice,
        });
        service.StateChanged += OnCareStateChanged;
        _care = service;
        try { service.ApplySettings(); }
        catch (Exception ex) { _viewModel?.Log("养成服务初始化失败：" + ex.Message); }
        UpdateAiTickTimer();
        return service;
    }

    /// <summary>当前配置 → 养成设置（数值夹到合理区间）。</summary>
    private PetCareSettings BuildCareSettings()
    {
        var cfg = _viewModel?.Cfg;
        return new PetCareSettings
        {
            Enabled = cfg?.PetCareEnabled ?? true,
            FullnessNatural = cfg?.PetFullnessNatural ?? true,
            FullnessLocked = cfg?.PetFullnessLocked ?? false,
            FullnessDecayPerHour = Math.Clamp(cfg?.PetFullnessDecayPerHour ?? 4, 0, 20),
            FullnessInitial = 70,
            CoinsNatural = cfg?.PetCoinsNatural ?? true,
            CoinsLocked = cfg?.PetCoinsLocked ?? false,
            CoinsInitial = 30,
            DailyTasksEnabled = cfg?.PetDailyTasksEnabled ?? true,
            HungryReminderEnabled = cfg?.PetHungryReminderEnabled ?? true,
            HungryThreshold = Math.Clamp(cfg?.PetHungryThreshold ?? 25, 0, 100),
            HungryReminderMinutes = Math.Clamp(cfg?.PetHungryReminderMinutes ?? 8, 1, 240),
        };
    }

    private void OnCareStateChanged(object? sender, EventArgs e)
    {
        // 金币 / 饱食度变化时聊天窗的养成 HUD 也要刷新：统一转发一次 AI 状态变化
        RaiseAiChatStateChanged();
    }

    /// <summary>养成提示（任务完成 / 金币不足）：写日志 + 聊天窗灰色系统提示。</summary>
    private void OnCareNotice(CareNoticeEventArgs e)
    {
        if (e is null || string.IsNullOrWhiteSpace(e.Text)) return;
        if (string.Equals(e.Text, _lastCareNotice, StringComparison.Ordinal)) return;
        _lastCareNotice = e.Text;
        _viewModel?.Log("养成：" + e.Text);
        try
        {
            if (e.Kind is CareNoticeKind.Reward or CareNoticeKind.Warning)
                EnsureAiChat().AppendNotice(e.Text);
        }
        catch { /* 聊天服务没准备好：只记日志 */ }
        RaiseAiChatStateChanged();
    }

    /// <summary>没有聊天气泡时也要能看到提示：桌面右下角没有 toast 系统，这里用状态栏 + 日志即可（保留占位）。</summary>
    private void ShowCareToast(string message, CareNoticeKind kind)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _viewModel?.Log("养成：" + message);
        _viewModel?.SetStatus(message);
    }

    /// <summary>投喂层窗口（第一次丢饭团时创建；坐标 / 嘴部点都是屏幕 DIP）。</summary>
    private PetFoodWindow EnsureFoodWindow()
    {
        if (_foodWindow is not null) return _foodWindow;

        var window = new PetFoodWindow(new PetFoodWindowOptions
        {
            GetMouthScreenPoint = GetPetMouthScreenPoint,
            GetPetScreenRect = () => _pet?.GetScreenRect(),
            OnEaten = OnRiceBallEaten,
            OnFeedingFocus = OnFeedingFocus,
            Log = message =>
            {
                _viewModel?.Log("投喂层：" + message);
                if (Environment.GetEnvironmentVariable("YLT_LIVE2D_FEED_TRACE") is "1" or "on" or "true")
                    WriteFeedTrace("投喂层：" + message);
            },
        });
        window.Closed += (_, _) => _foodWindow = null;
        _foodWindow = window;
        return window;
    }

    /// <summary>嘴部中心的屏幕坐标（桌宠不可见 / 模型没加载 / 拿不到脸 = null）。</summary>
    private Point? GetPetMouthScreenPoint()
    {
        var pet = _pet;
        var runtime = _runtime;
        if (pet is not { IsVisible: true } || runtime is not { IsLoaded: true })
        {
            TraceFeed($"嘴部不可用：pet={pet is { IsVisible: true }}，runtimeLoaded={runtime is { IsLoaded: true }}");
            return null;
        }
        if (!runtime.TryGetMouthCanvasCenter(out var canvasX, out var canvasY))
        {
            TraceFeed("嘴部不可用：TryGetMouthCanvasCenter=false（脸部件包围盒没拿到？）");
            return null;
        }
        if (!pet.TryCanvasToScreen(canvasX, canvasY, out var point))
        {
            TraceFeed("嘴部不可用：PetWindow.TryCanvasToScreen=false（模型/窗口尺寸没准备好）");
            return null;
        }

        // 调试钩子：YLT_LIVE2D_FEED_TRACE=1 时每秒打一行嘴部坐标（投喂定位排错用）
        if (Environment.GetEnvironmentVariable("YLT_LIVE2D_FEED_TRACE") is "1" or "on" or "true")
        {
            var now = _clock.Elapsed;
            if (_lastFeedTraceAt == TimeSpan.MinValue || now - _lastFeedTraceAt > TimeSpan.FromSeconds(1))
            {
                _lastFeedTraceAt = now;
                var petRect = pet.GetScreenRect();
                var traceLine =
                    $"投喂定位：嘴部画布 ({canvasX:0},{canvasY:0}) → 屏幕 ({point.X:0},{point.Y:0})；" +
                    $"桌宠窗口 {petRect?.Left:0},{petRect?.Top:0} {petRect?.Width:0}×{petRect?.Height:0}" +
                    $"；嘴半径（画布）{runtime.MouthCanvasRadius:0}";
                _viewModel?.Log(traceLine);
                WriteFeedTrace(traceLine);
            }
        }

        return point;
    }

    /// <summary>调试钩子：把一行投喂定位信息写进 Data\live2d\feed-trace.log（只在 YLT_LIVE2D_FEED_TRACE 打开时写）。</summary>
    private void TraceFeed(string line)
    {
        if (Environment.GetEnvironmentVariable("YLT_LIVE2D_FEED_TRACE") is not ("1" or "on" or "true")) return;
        var now = _clock.Elapsed;
        if (_lastFeedTraceAt != TimeSpan.MinValue && now - _lastFeedTraceAt <= TimeSpan.FromSeconds(1)) return;
        _lastFeedTraceAt = now;
        WriteFeedTrace(line);
    }

    private void WriteFeedTrace(string line)
    {
        try
        {
            var path = _viewModel?.Storage.PathOf("feed-trace.log");
            if (!string.IsNullOrEmpty(path)) File.AppendAllText(path, line + Environment.NewLine);
        }
        catch { /* 调试钩子失败不影响投喂 */ }
    }

    /// <summary>饭团默认出现位置：桌宠左侧、贴地放（静止好抓；拖动甩出去后才有重力弹跳）。</summary>
    private Point ComputeFoodSpawnPoint()
    {
        var area = SystemParameters.WorkArea;
        var pet = _pet;
        double x;
        if (pet is { IsVisible: true } && pet.ActualWidth > 2)
        {
            x = pet.Left - 150;
        }
        else
        {
            x = area.Left + (area.Width * 0.5);
        }

        x = Math.Clamp(x, area.Left + 60, area.Right - 60);
        var y = Math.Clamp(area.Bottom - 40, area.Top + 60, area.Bottom - 10);
        return new Point(x, y);
    }

    /// <summary>投喂层每帧推来的「饭团靠近」状态：转给模型做凑近 / 张嘴。</summary>
    private void OnFeedingFocus(float normalizedX, float normalizedY, float strength, float mouthOpen)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;
        if (strength <= 0.01f && mouthOpen <= 0.01f)
        {
            runtime.ClearFeedFocus();
        }
        else
        {
            runtime.SetFeedFocus(normalizedX, normalizedY, strength, mouthOpen);
        }
    }

    /// <summary>饭团真的掉进嘴里了：饱食度 / 好感度 / 每日任务 + 嚼嚼嚼 → 吞咽 → 说一句。</summary>
    private void OnRiceBallEaten(RiceBallKind kind, Point screenPoint)
    {
        try
        {
            var care = EnsureCare();
            var result = care.ApplyEat(kind, DateTimeOffset.Now);
            _viewModel?.Log(
                $"大肥鱼吃掉了{RiceBallCatalog.Get(kind).Name}：饱食度 {result.FullnessAfter:0}（{FeedingLines.TierText(result.Tier)}），" +
                $"好感度 +{result.AffectionGain:0.#}" +
                (result.CoinsRewarded > 0 ? $"、任务奖励 +{result.CoinsRewarded} 金币" : ""));

            if (result.AffectionGain > 0)
            {
                try { EnsureAiChat().AddAffection(result.AffectionGain); }
                catch (Exception ex) { _viewModel?.Log("投喂加好感度失败：" + ex.Message); }
            }

            var runtime = _runtime;
            if (runtime is { IsLoaded: true })
            {
                runtime.ClearFeedFocus();
                runtime.StartEating(1.5, 0.65);
            }

            // 好感度 / 饱食度变化完记得让界面刷新（Care 自己也会发 StateChanged）
            RaiseAiChatStateChanged();
            _ = AnnounceAfterEatingAsync(result);
        }
        catch (Exception ex)
        {
            _viewModel?.Log("处理投喂失败：" + ex.Message);
        }
    }

    /// <summary>等嚼完 + 咽下去，再按「吃饱 / 没吃饱 / 很饿」说一句（语音 + 气泡 + 聊天记录 + 表情）。</summary>
    private async Task AnnounceAfterEatingAsync(FeedResult result)
    {
        try
        {
            await Task.Delay(2200);   // 1.5s 咀嚼 + 0.65s 吞咽，稍微多等一点
            var address = BuildAiPersonaSettings().ResolvedAddress;
            var line = FeedingLines.PickAfterEat(result.Tier, address);
            var puff = result.Tier switch
            {
                FullnessTier.Full => 0f,
                FullnessTier.Normal => 0.15f,
                FullnessTier.Hungry => 0.3f,
                _ => 0.4f,
            };
            ApplyCareExpression(FeedingLines.GetExpressionKeyword(result.Tier, afterEat: true), 7, puff);
            try { EnsureAiChat().AppendLocalPetMessage(line); } catch { /* 聊天服务没准备好就只说话 */ }
            SpeakText(line, result.Tier switch
            {
                FullnessTier.Full => SpeechToneCatalog.ForFeedSatisfied(),
                FullnessTier.Starving => SpeechToneCatalog.ForFeedStarving(),
                _ => SpeechToneCatalog.ForFeedStillHungry(),
            }, allowAutoGesture: false);
            _viewModel?.Log("投喂台词：" + line);
        }
        catch (Exception ex)
        {
            _viewModel?.Log("投喂台词播放失败：" + ex.Message);
        }
    }

    /// <summary>饿的时候主动说话（由 2 秒调度检查；带难受表情 + 鼓嘴）。</summary>
    private void UpdateHungryReminder()
    {
        var vm = _viewModel;
        var care = _care;
        if (vm is null || care is null) return;
        var cfg = vm.Cfg;
        if (!cfg.PetCareEnabled || !cfg.PetHungryReminderEnabled) return;
        if (!IsPageOrPetVisible || IsSpeaking) return;

        var threshold = Math.Clamp(cfg.PetHungryThreshold, 0, 100);
        if (care.Fullness > threshold)
        {
            _hungryReminderScheduled = false;
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Clamp(cfg.PetHungryReminderMinutes, 1, 240));
        if (!_hungryReminderScheduled)
        {
            // 第一次只排期：避免刚启动 / 刚变饿就连环喊
            _hungryReminderScheduled = true;
            _nextHungryReminderAt = _clock.Elapsed + interval;
            return;
        }
        if (_clock.Elapsed < _nextHungryReminderAt) return;
        _nextHungryReminderAt = _clock.Elapsed + interval;

        var address = BuildAiPersonaSettings().ResolvedAddress;
        var line = FeedingLines.PickHungryReminder(address);
        var tier = care.Tier;
        ApplyCareExpression(tier == FullnessTier.Starving ? "流冷汗" : "", 5, 0.35f);
        try { EnsureAiChat().AppendLocalPetMessage(line); } catch { /* 忽略 */ }
        SpeakText(line, SpeechToneCatalog.ForHungryReminder(), allowAutoGesture: false);
        vm.Log($"饿了主动说话（饱食 {care.Fullness:0} / {care.TierText}）：{line}");
        RaiseAiChatStateChanged();
    }

    /// <summary>按表情文件名关键词换表情（找不到就跳过），并设置临时收回时间 + 鼓嘴。</summary>
    private void ApplyCareExpression(string keyword, double seconds, float puff)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        try { runtime.MoodPuffAmount = Math.Clamp(puff, 0, 1); } catch { /* 忽略 */ }
        if (string.IsNullOrWhiteSpace(keyword)) return;

        var expression = runtime.Expressions.FirstOrDefault(entry =>
            entry.Name.Contains(keyword, StringComparison.Ordinal));
        if (expression is null) return;
        ApplyExpression(expression, 0.35);
        _aiExpressionClearAt = _clock.Elapsed + TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 30));
    }

    /// <summary>程序退出：停投喂层、落盘养成状态。</summary>
    private void DisposeCareBlocking()
    {
        ClearFoodLayer();
        try
        {
            if (_foodWindow is not null)
            {
                _foodWindow.ClearAll();
                _foodWindow.Close();
            }
        }
        catch { /* 退出流程忽略 */ }
        _foodWindow = null;

        try
        {
            if (_care is not null)
            {
                _care.StateChanged -= OnCareStateChanged;
                _care.Dispose();
            }
        }
        catch { /* 退出流程忽略 */ }
        _care = null;
    }
}
