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
    private AiChatService EnsureAiChat()
    {
        if (_aiChat is not null) return _aiChat;

        var vm = EnsureViewModel();
        var service = new AiChatService(new AiChatServiceOptions
        {
            Storage = vm.Storage,
            RequestOptions = BuildAiRequestOptions,
            Persona = BuildAiPersonaSettings,
            Affection = BuildAffectionSettings,
            HistoryTurns = () => Math.Clamp(vm.Cfg.AiHistoryTurns, 0, 20),
            Proactive = BuildAiProactiveSettings,
            OfflineFallback = PickAiOfflineReply,
            Log = message => _viewModel?.Log(message),
        });

        service.StateChanged += OnAiChatStateChanged;
        service.ReplyReady += OnAiReplyReady;
        _aiChat = service;

        try { service.ApplySettings(); }
        catch (Exception ex) { _viewModel?.Log("AI 聊天服务初始化失败：" + ex.Message); }

        return service;
    }

    /// <summary>
    /// 当前配置 → 请求参数：优先用全局 AI 设置（主页设置 → AI 设置）；总开关 / 本工具开关关着时
    /// Key 为空（聊天会走离线兜底）。全局没填 Key 时兼容旧版 Live2D 自己的配置。
    /// </summary>
    private AiRequestOptions BuildAiRequestOptions()
    {
        var cfg = _viewModel?.Cfg;
        var toolEnabled = CoreAi.AiRuntime.IsToolEnabled("live2d");
        var globalKey = toolEnabled ? CoreAi.AiRuntime.GetApiKey() : "";

        if (!string.IsNullOrWhiteSpace(globalKey))
        {
            var global = CoreAi.AiRuntime.CreateOptions("live2d");
            return new AiRequestOptions
            {
                ApiKey = global.ApiKey,
                BaseUrl = global.BaseUrl,
                Model = global.Model,
                Thinking = MapGlobalThinking(global.Thinking),
                MaxTokens = Math.Clamp(global.MaxTokens, 40, 1000),
                JsonOutput = true,
            };
        }

        var baseUrl = cfg?.AiBaseUrl?.Trim();
        var model = cfg?.AiModel?.Trim();
        return new AiRequestOptions
        {
            ApiKey = toolEnabled ? AiSecretStore.Unprotect(cfg?.AiApiKeyProtected) : "",
            BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? AiRequestOptions.DefaultBaseUrl : baseUrl,
            Model = string.IsNullOrWhiteSpace(model) ? AiRequestOptions.DefaultModel : model,
            Thinking = AiThinkingLevels.FromConfig(cfg?.AiThinkingLevel),
            MaxTokens = Math.Clamp(cfg?.AiMaxTokens ?? 160, 40, 1000),
            JsonOutput = true,
        };
    }

    /// <summary>Core 的思考枚举 → Live2D 旧版枚举（两套取值一样，保持边界清晰）。</summary>
    private static AiThinkingLevel MapGlobalThinking(CoreAi.AiThinkingLevel level) => level switch
    {
        CoreAi.AiThinkingLevel.Low => AiThinkingLevel.Low,
        CoreAi.AiThinkingLevel.Medium => AiThinkingLevel.Medium,
        CoreAi.AiThinkingLevel.High => AiThinkingLevel.High,
        _ => AiThinkingLevel.Off,
    };

    /// <summary>当前配置 → 人格 / 称呼 / 属性 / 自我设定（自定义称呼、自称优先）。</summary>
    private AiPersonaSettings BuildAiPersonaSettings()
    {
        var cfg = _viewModel?.Cfg;
        return new AiPersonaSettings
        {
            PersonaId = cfg?.AiPersonaId ?? "gentle",
            CustomPersona = cfg?.AiPersonaCustom ?? "",
            AddressPreset = string.IsNullOrWhiteSpace(cfg?.AiAddressPreset) ? "主人" : cfg.AiAddressPreset,
            AddressCustom = cfg?.AiAddressCustom ?? "",
            SelfPreset = string.IsNullOrWhiteSpace(cfg?.AiSelfPreset) ? "我" : cfg.AiSelfPreset,
            SelfCustom = cfg?.AiSelfCustom ?? "",
            Attributes = cfg?.AiAttributes ?? "",
            CustomSetting = cfg?.AiCustomSetting ?? "",
            PetName = "大肥鱼",
        };
    }

    /// <summary>当前配置 → 好感度自然模式规则（数值夹到合理区间）。</summary>
    private AffectionSettings BuildAffectionSettings()
    {
        var cfg = _viewModel?.Cfg;
        return new AffectionSettings
        {
            NaturalMode = cfg?.AiAffectionNatural ?? true,
            FloorEnabled = cfg?.AiAffectionFloorEnabled ?? true,
            Floor = Math.Clamp(cfg?.AiAffectionFloor ?? 20, 0, 100),
            GainPerChat = Math.Clamp(cfg?.AiAffectionGainPerChat ?? 1.0, 0, 5),
            DecayPerDay = Math.Clamp(cfg?.AiAffectionDecayPerDay ?? 3.0, 0, 20),
            DecayAfterHours = Math.Clamp(cfg?.AiAffectionDecayAfterHours ?? 24, 1, 240),
            UseModelDelta = cfg?.AiAffectionModelDelta ?? true,
            Locked = cfg?.AiAffectionLocked ?? false,
        };
    }

    /// <summary>当前配置 → 主动聊天规则（间隔 / 久未回复门限夹取）。</summary>
    private AiProactiveSettings BuildAiProactiveSettings()
    {
        var cfg = _viewModel?.Cfg;
        return new AiProactiveSettings
        {
            Enabled = cfg?.AiProactiveEnabled ?? false,
            IntervalMinutes = Math.Clamp(cfg?.AiProactiveIntervalMinutes ?? 20, 3, 360),
            IdleReminderEnabled = cfg?.AiIdleReminderEnabled ?? true,
            IdleSilenceMinutes = Math.Clamp(cfg?.AiIdleSilenceMinutes ?? 10, 1, 720),
        };
    }

    private void OnAiChatStateChanged(object? sender, EventArgs e) => RaiseAiChatStateChanged();

    private void RaiseAiChatStateChanged()
    {
        try { AiChatStateChanged?.Invoke(this, EventArgs.Empty); } catch { /* 订阅方异常不影响聊天 */ }
    }

    /// <summary>聊天窗里改了配置（主动聊天 / 自然好感度 / 语音）：立刻套用并刷新测试页绑定。</summary>
    private void OnAiChatWindowConfigChanged()
    {
        ApplyAiSettings();
        SaveConfigNow();
        try { _viewModel?.RefreshAllBindings(); } catch { /* 页面没开时忽略 */ }
    }

    private void OnAiChatWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not AiChatWindow window || !ReferenceEquals(window, _aiChatWindow)) return;
        window.FollowToggled -= OnAiChatWindowFollowToggled;
        _aiChatWindow = null;
        if (_viewModel is not null) _viewModel.Cfg.AiChatWindowOpen = false;
        SaveConfigNow();
        UpdateAiTickTimer();
        RaiseAiChatStateChanged();
    }

    /// <summary>聊天窗拖动 / 点 📌：保存「跟随 / 自由摆放」状态；重新开启跟随时立刻贴回桌宠旁边。</summary>
    private void OnAiChatWindowFollowToggled(object? sender, EventArgs e)
    {
        if (sender is not AiChatWindow window) return;
        var vm = _viewModel;
        if (vm is not null)
        {
            vm.Cfg.AiChatWindowFollow = window.FollowPet;
            if (window.FollowPet)
            {
                vm.Cfg.AiChatWindowLeft = -99999;
                vm.Cfg.AiChatWindowTop = -99999;
            }
        }

        if (window.FollowPet) UpdateAiChatWindowPosition();
        SaveConfigNow();
    }

    /// <summary>让主窗口到前面（聊天窗 ⚙ / 桌宠菜单「设置」用；工具工程引用不到外壳的 MainViewModel，只能激活窗口）。</summary>
    private void OpenToolPageFromPet()
    {
        try
        {
            if (Application.Current?.MainWindow is { } mainWindow)
            {
                if (mainWindow.WindowState == WindowState.Minimized) mainWindow.WindowState = WindowState.Normal;
                mainWindow.Activate();
                _viewModel?.Log("已把主窗口叫到前面：侧边栏「桌面 → Live2D 桌宠」里的「AI 聊天」卡可以改设置");
            }
        }
        catch (Exception ex)
        {
            _viewModel?.Log("打开设置失败：" + ex.Message);
        }
    }

    /// <summary>每帧把聊天窗贴到桌宠下方 / 左侧（跟随拖动 / 缩放 / 多屏）；桌宠不在时不重定位，保持原位。</summary>
    private void UpdateAiChatWindowPosition()
    {
        var window = _aiChatWindow;
        if (window is null || !window.IsChatVisible) return;
        var pet = _pet;
        if (pet is not { IsVisible: true }) return;
        try { window.PlaceBelow(pet); } catch { /* 窗口正在切换：忽略 */ }
    }

    /// <summary>
    /// 调试钩子：<c>YLT_LIVE2D_CHAT_POS=left,top</c> 把聊天窗摆成「用户手动位置」，
    /// 用于验收「手动拖动后不会再被每帧拽回桌宠旁边」。
    /// </summary>
    private void TryApplyAiChatDebugPosition()
    {
        var window = _aiChatWindow;
        if (window is null) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_CHAT_POS")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var left) ||
            !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var top))
        {
            _viewModel?.Log("YLT_LIVE2D_CHAT_POS 格式应为 left,top：" + raw);
            return;
        }

        window.PlaceManually(left, top);
        _viewModel?.Log($"调试：聊天窗已摆到手动位置 ({left:0},{top:0})，不再跟随桌宠");
    }

    /// <summary>按「页面 / 桌宠 / 聊天窗是否有人看着」启停 2 秒一次的调度（AI 掉值/主动说话 + 饱食度结算）。</summary>
    private void UpdateAiTickTimer()
    {
        if (_shutdown) return;

        var need = (_aiChat is not null || _care is not null) && (IsPageOrPetVisible || IsAiChatWindowVisible);
        if (!need)
        {
            _aiTickTimer?.Stop();
            return;
        }

        if (_aiTickTimer is null)
        {
            _aiTickTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _aiTickTimer.Tick += OnAiTick;
        }
        if (!_aiTickTimer.IsEnabled) _aiTickTimer.Start();
    }

    private void OnAiTick(object? sender, EventArgs e)
    {
        // 养成：摸头每日任务（用模型互动计数，关掉「互动语音」也能完成）
        try
        {
            var runtime = _runtime;
            if (runtime is { IsLoaded: true })
            {
                var count = runtime.InteractionEventCount;
                var diff = count - _lastInteractionEventCount;
                _lastInteractionEventCount = count;
                if (diff > 0 && string.Equals(runtime.LastInteractionVoiceEvent, "pat_head", StringComparison.OrdinalIgnoreCase))
                {
                    // 一次调度里连续摸了好几下：按次数补记（最多 8 次，防异常值）
                    for (var i = 0; i < Math.Min(diff, 8); i++)
                        _care?.ReportDailyEvent(DailyTaskKind.PetHead, DateTimeOffset.Now);
                }
            }
        }
        catch (Exception ex)
        {
            _viewModel?.Log("每日任务（摸头）记录失败：" + ex.Message);
        }

        // 养成：饱食度按时间掉值 / 跨天重置每日任务 / 饿了主动说话
        try
        {
            _care?.Tick(DateTimeOffset.Now);
            UpdateHungryReminder();
        }
        catch (Exception ex)
        {
            if (_lastAiError != ex.Message)
            {
                _lastAiError = ex.Message;
                _viewModel?.Log("养成结算出错：" + ex.Message);
            }
        }

        var chat = _aiChat;
        if (chat is null) return;
        try
        {
            chat.TickSchedule(DateTimeOffset.Now, IsPageOrPetVisible || IsAiChatWindowVisible);
        }
        catch (Exception ex)
        {
            if (_lastAiError == ex.Message) return;
            _lastAiError = ex.Message;
            _viewModel?.Log("AI 主动说话调度出错：" + ex.Message);
        }
    }

    /// <summary>拿到 AI 回复：换表情 / 鼓嘴 + 手势 + 说话（声音 / 口型 / 气泡同步）。</summary>
    private void OnAiReplyReady(object? sender, AiReplyEventArgs e)
    {
        var reply = e.Reply;
        if (reply is null || string.IsNullOrWhiteSpace(reply.Text)) return;

        var kindText = e.Proactive switch
        {
            AiProactiveKind.IdleReminder => "（久未回复撒娇）",
            AiProactiveKind.Chatter => "（主动搭话）",
            _ => "",
        };
        _viewModel?.Log($"AI 回复{kindText}：{reply.Text}" +
                        (string.IsNullOrWhiteSpace(reply.Emotion) ? "" : $"［情绪 {reply.Emotion}］") +
                        (string.IsNullOrWhiteSpace(reply.Action) ? "" : $"［动作 {reply.Action}］"));

        var cfg = _viewModel?.Cfg;
        var effects = cfg?.AiMoodEffects == true;
        var gestureId = effects ? PickAiGesture(reply.Action) : "";

        if (effects) ApplyAiMoodEffects(reply, e.Proactive is not null);

        // 每日任务：聊一次（主动搭话不算「用户陪着聊」，只算用户发起的回复）
        if (e.Proactive is null)
        {
            try { _care?.ReportDailyEvent(DailyTaskKind.Chat, DateTimeOffset.Now); }
            catch (Exception ex) { _viewModel?.Log("每日任务（聊天）记录失败：" + ex.Message); }
        }

        if (cfg?.AiSpeakReply == true)
        {
            // 复用既有 TTS 链路：合成完成、真正开始播放时才弹气泡 + 摆动作（声音 / 口型 / 气泡同一时刻）
            _ = SpeakAsyncCore(reply.Text, gestureId, SpeechToneCatalog.ForAiEmotion(reply.Emotion));
        }
        else
        {
            // 不朗读也要有文字气泡：显示一段时间后自动淡出
            ShowBubble(reply.Text);
            HideBubbleSoon();
        }

        RaiseAiChatStateChanged();
    }

    /// <summary>情绪标签 → 表情 / 鼓嘴表现（好感度高容易脸红冒爱心眼，低 / 吃醋容易黑脸鼓嘴）。</summary>
    private void ApplyAiMoodEffects(AiReply reply, bool proactive)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        var affection = _aiChat?.Affection;
        var mood = affection?.Mood ?? AiMood.Normal;
        var emotion = NormalizeAiEmotion(reply.Emotion, mood);

        var puff = 0f;
        if (emotion is "angry" or "jealous" or "cold" || mood == AiMood.Angry) puff = 0.65f;
        else if (emotion == "sad") puff = 0.3f;
        else if (mood == AiMood.Sulky) puff = 0.35f;
        try { runtime.MoodPuffAmount = puff; } catch { /* 老模型没有鼓嘴参数：忽略 */ }

        var expression = PickAiExpression(emotion, mood, proactive);
        if (expression is not null)
        {
            ApplyExpression(expression, 0.35);
            _aiExpressionClearAt = _clock.Elapsed + TimeSpan.FromSeconds(emotion == "love" ? 7 : 5);
        }
        else if (puff > 0)
        {
            _aiExpressionClearAt = _clock.Elapsed + TimeSpan.FromSeconds(5);
        }
        else
        {
            ClearExpressions(0.6);
            _aiExpressionClearAt = TimeSpan.MinValue;
        }
    }

    /// <summary>帧循环里到期把 AI 临时表情 / 鼓嘴收回（别一直红着脸）。</summary>
    private void UpdateAiMoodEffectsExpiry()
    {
        if (_aiExpressionClearAt == TimeSpan.MinValue || _clock.Elapsed < _aiExpressionClearAt) return;
        _aiExpressionClearAt = TimeSpan.MinValue;
        try
        {
            if (_runtime is not null) _runtime.MoodPuffAmount = 0f;
            _runtime?.ClearExpressions(0.9);
        }
        catch { /* 忽略 */ }
    }

    /// <summary>情绪标签归一化（模型可能给中文 / 大写 / 空；空 = 按好感度档位推断）。</summary>
    private static string NormalizeAiEmotion(string? emotion, AiMood mood)
    {
        var tag = (emotion ?? "").Trim().ToLowerInvariant();
        if (tag.Length > 0)
        {
            if (tag.Contains("love") || tag.Contains("heart") || tag.Contains("爱")) return "love";
            if (tag.Contains("shy") || tag.Contains("害羞") || tag.Contains("blush")) return "shy";
            if (tag.Contains("jealous") || tag.Contains("醋") || tag.Contains("吃醋")) return "jealous";
            if (tag.Contains("angry") || tag.Contains("生气") || tag.Contains("怒")) return "angry";
            if (tag.Contains("cold") || tag.Contains("黑脸") || tag.Contains("冷")) return "cold";
            if (tag.Contains("sad") || tag.Contains("难过") || tag.Contains("哭")) return "sad";
            if (tag.Contains("surprised") || tag.Contains("惊讶") || tag.Contains("惊")) return "surprised";
            if (tag.Contains("happy") || tag.Contains("开心") || tag.Contains("笑")) return "happy";
            if (tag.Contains("neutral") || tag.Contains("normal") || tag.Contains("平常")) return "neutral";
        }

        return mood switch
        {
            AiMood.Love => "love",
            AiMood.Happy => "happy",
            AiMood.Sulky => "sulky",
            AiMood.Angry => "angry",
            _ => "neutral",
        };
    }

    /// <summary>情绪 → 表情文件（按名字包含匹配；模型没有的表情自动跳过）。</summary>
    private ExpressionEntry? PickAiExpression(string emotion, AiMood mood, bool proactive)
    {
        var runtime = _runtime;
        if (runtime is null || !runtime.IsLoaded) return null;

        var affection = _aiChat?.Affection;
        var candidates = new List<string>();
        switch (emotion)
        {
            case "love":
                candidates.Add("爱心眼");
                candidates.Add("脸红");
                break;
            case "shy":
                candidates.Add("脸红");
                candidates.Add("＞＜");
                break;
            case "happy":
                if (affection?.IsBlushLikely(_aiMoodRandom.NextDouble()) == true) candidates.Add("脸红");
                break;
            case "jealous":
            case "cold":
                candidates.Add("黑脸");
                candidates.Add("屑屑眼");
                break;
            case "angry":
            case "sulky":
                candidates.Add("黑脸");
                candidates.Add("＞＜");
                break;
            case "sad":
                candidates.Add("流泪");
                break;
            case "surprised":
                candidates.Add("圈圈眼");
                break;
        }

        // 好感度高的时候随机脸红 / 爱心眼（自然一点，不是每次都说）
        if (candidates.Count == 0 && affection is not null && affection.Value >= 70 &&
            affection.IsBlushLikely(_aiMoodRandom.NextDouble()))
        {
            candidates.Add(affection.Value >= 85 ? "爱心眼" : "脸红");
        }

        // 主动搭话时表情收敛一点：只在心动档位冒爱心眼
        if (proactive && candidates.Count > 0 && !candidates[0].Contains("爱心眼") &&
            affection?.Value < 80)
        {
            candidates.Clear();
        }

        foreach (var name in candidates)
        {
            var expression = runtime.Expressions.FirstOrDefault(entry =>
                entry.Name.Contains(name, StringComparison.Ordinal));
            if (expression is not null) return expression;
        }
        return null;
    }

    /// <summary>动作标签 → 手势（支持英文别名；none / 空 = 不摆动作，交给自动小动作）。
    /// 手势只剩作者原生手势（参数姿势已删——手臂参数画面上看不出变化）。</summary>
    private static string PickAiGesture(string? action)
    {
        var tag = (action ?? "").Trim().ToLowerInvariant();
        return tag switch
        {
            "point" or "指" => "竖起食指",
            "grass" or "狗尾草" => "拿起狗尾草",
            "hand_on_chest" or "抱胸" => "抱胸致意",
            _ => "",
        };
    }

    // ---------- 离线兜底（没填 API Key / 请求失败时也有得聊） ----------

    private static readonly (string[] Keys, string[] Replies)[] AiOfflineReplyRules =
    {
        (new[] { "你好", "嗨", "hi", "hello", "在吗", "在不在" },
            new[] { "在的在的～叫我做什么呀？", "嗨嗨～我一直在这里喔。" }),
        (new[] { "累", "困", "疲惫", "加班", "辛苦" },
            new[] { "辛苦啦～先休息一下，我陪着你。", "累了就靠一会儿吧，我不吵你。" }),
        (new[] { "开心", "高兴", "好耶", "哈哈" },
            new[] { "嘿嘿，你开心我就开心～", "好耶！今天一定是顺利的一天！" }),
        (new[] { "难过", "伤心", "不开心", "郁闷", "烦" },
            new[] { "抱抱…不开心的事先放一放。", "别难过嘛，我把我最喜欢的星星分你一颗。" }),
        (new[] { "晚安", "睡了", "睡觉" },
            new[] { "晚安，做个好梦～梦里也要有我喔。", "去睡吧，我帮你把今天收好尾巴～" }),
        (new[] { "喜欢你", "爱你", "么么", "亲亲" },
            new[] { "唔…我也最喜欢你啦！…才没有害羞呢。", "诶嘿嘿，这种话要小声一点说啦。" }),
        (new[] { "摸头", "摸摸" },
            new[] { "诶嘿…摸头会让我变笨的啦…再摸一下也不是不行。", "唔…好舒服，再多摸一会儿也可以喔。" }),
        (new[] { "工作", "上班", "学习", "写代码" },
            new[] { "工作再忙也要记得站起来活动一下喔。", "加油！写完这一段我们就休息一下好不好？" }),
    };

    private static readonly string[] AiOfflineFallbackReplies =
    {
        "唔…这样呀，那你想听听我的想法吗？",
        "诶嘿嘿，我好像没太听懂，但我会认真听的～",
        "和你聊天真开心，再多说一点嘛。",
        "嗯嗯，我在呢，继续说嘛～",
        "这个嘛…我可能需要一点点提示～",
    };

    /// <summary>离线兜底回复（关键词匹配；给没填 API Key / 网络失败时用）。</summary>
    private static string PickAiOfflineReply(string userText)
    {
        var text = userText ?? "";
        foreach (var rule in AiOfflineReplyRules)
        {
            foreach (var key in rule.Keys)
            {
                if (text.Contains(key, StringComparison.OrdinalIgnoreCase))
                    return rule.Replies[_sharedRandom.Next(rule.Replies.Length)];
            }
        }
        return AiOfflineFallbackReplies[_sharedRandom.Next(AiOfflineFallbackReplies.Length)];
    }

    private static readonly Random _sharedRandom = new();

    // ---------- 截图冒烟：YLT_LIVE2D_SHOT_CHAT=<png> ----------

    private void TryBeginAiChatShot()
    {
        if (_aiChatShotApplied) return;
        var path = Environment.GetEnvironmentVariable("YLT_LIVE2D_SHOT_CHAT")?.Trim();
        if (string.IsNullOrEmpty(path)) return;
        if (_viewModel is null) return;
        _aiChatShotApplied = true;
        _aiChatShotPath = path;
        _ = RunAiChatShotAsync(path);
    }

    private async Task RunAiChatShotAsync(string path)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;
        try
        {
            // 先放出桌宠（截图模式同步加载模型），再把聊天窗按「桌宠下方 / 左侧」贴上去，
            // 最后把两个窗口拼成一张桌面视角的图，验证定位 + 试管控件 + 气泡版式。
            ShowPet();
            var waitModel = Stopwatch.StartNew();
            while (waitModel.ElapsedMilliseconds < 15_000 && !IsLoaded) await Task.Delay(100);
            await Task.Delay(500);

            ShowAiChatWindow();
            if (_aiChatWindow is null)
            {
                viewModel.Log("聊天窗截图：聊天窗没打开");
                return;
            }
            _aiChatWindow.LoadDemoMessages();
            await Task.Delay(800);
            UpdateAiChatWindowPosition();

            var pet = _pet;
            var chatRoot = _aiChatWindow.Content as FrameworkElement;
            if (pet is null || chatRoot is null || chatRoot.ActualWidth < 2 || chatRoot.ActualHeight < 2 || !IsLoaded)
            {
                viewModel.Log("聊天窗截图：桌宠 / 聊天窗还没准备好");
                return;
            }

            var petBitmap = pet.RenderWindowBitmap();
            var chatWidth = (int)Math.Ceiling(chatRoot.ActualWidth);
            var chatHeight = (int)Math.Ceiling(chatRoot.ActualHeight);
            var chatVisual = new DrawingVisual();
            using (var dc = chatVisual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x24)), null, new Rect(0, 0, chatWidth, chatHeight));
                dc.DrawRectangle(new VisualBrush(chatRoot), null, new Rect(0, 0, chatWidth, chatHeight));
            }
            var chatBitmap = new RenderTargetBitmap(chatWidth, chatHeight, 96, 96, PixelFormats.Pbgra32);
            chatBitmap.Render(chatVisual);

            // 按窗口在屏幕上的相对位置拼图（聊天窗一般在桌宠左侧或下方）
            var minLeft = Math.Min(pet.Left, _aiChatWindow.Left);
            var minTop = Math.Min(pet.Top, _aiChatWindow.Top);
            var maxRight = Math.Max(pet.Left + pet.ActualWidth, _aiChatWindow.Left + chatWidth);
            var maxBottom = Math.Max(pet.Top + pet.ActualHeight, _aiChatWindow.Top + chatHeight);
            var width = (int)Math.Ceiling(Math.Max(1, maxRight - minLeft));
            var height = (int)Math.Ceiling(Math.Max(1, maxBottom - minTop));

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x24)), null, new Rect(0, 0, width, height));
                dc.DrawImage(petBitmap, new Rect(pet.Left - minLeft, pet.Top - minTop,
                    pet.ActualWidth, pet.ActualHeight));
                dc.DrawRectangle(new VisualBrush(chatRoot), null, new Rect(
                    _aiChatWindow.Left - minLeft, _aiChatWindow.Top - minTop, chatWidth, chatHeight));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            await using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }
            viewModel.Log($"聊天窗截图已保存：{path}（{width}×{height}，桌宠 {(int)pet.ActualWidth}×{(int)pet.ActualHeight}，聊天窗 {chatWidth}×{chatHeight}）");
        }
        catch (Exception ex)
        {
            viewModel.Log("聊天窗截图失败：" + ex.Message);
        }
        finally
        {
            await Task.Delay(200);
            Application.Current?.Shutdown();
        }
    }

    /// <summary>程序退出：停 AI 调度、关聊天窗、落盘聊天记录 / 好感度。</summary>
    private void DisposeAiBlocking()
    {
        try { _aiTickTimer?.Stop(); } catch { /* 忽略 */ }
        _aiTickTimer = null;

        try
        {
            if (_aiChatWindow is not null)
            {
                _aiChatWindow.Closed -= OnAiChatWindowClosed;
                _aiChatWindow.HideChat();
                _aiChatWindow.Close();
            }
        }
        catch { /* 退出流程忽略 */ }
        _aiChatWindow = null;

        try
        {
            if (_aiChat is not null)
            {
                _aiChat.StateChanged -= OnAiChatStateChanged;
                _aiChat.ReplyReady -= OnAiReplyReady;
                _aiChat.Dispose();
            }
        }
        catch { /* 退出流程忽略 */ }
        _aiChat = null;
    }

    // ===================== 桌宠鼠标互动（热区事件 → 软妹台词 + 语音/气泡/口型） =====================

    /// <summary>互动热区 → 台词（参考 fulaska 的 phrases.js 语气：短、轻、偶尔嘴硬；同一句尽量不连发）。</summary>
    private static readonly Dictionary<string, string[]> InteractionVoiceLines = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pat_head"] = new[]
        {
            "嘿嘿…好舒服呀～", "再摸摸头嘛…", "头发要乱啦～", "摸头会变笨的啦…",
            "唔…好舒服，再多摸一会儿也可以喔。",
        },
        ["face_cycle"] = new[]
        {
            "看我～", "这样好看吗？", "换了个表情，怎么样？", "嘿嘿，有没有被我电到？",
            "这个表情…喜欢吗？",
        },
        ["pinch"] = new[]
        {
            "呀！别、别捏啦……", "呀！脸要变形了啦…", "呜…别捏啦～", "轻一点嘛…",
            "要漏气了要漏气了！", "再捏我就生气了喔…大概。",
        },
        ["tickle"] = new[]
        {
            "哈哈…痒、别挠了！", "别挠啦～", "好痒呀…", "别、别挠那里！", "嘿嘿…不行不行。",
        },
        ["protect"] = new[]
        {
            "呀！不、不给看～", "这里不行哦。", "别一直戳这里…", "衣服要皱了啦。",
            "再碰就咬你了喔！",
        },
        ["hand"] = new[]
        {
            "看我的手指～", "要牵手吗？", "手在这里哦。", "别捏手指啦。", "嗯？怎么了？",
        },
        ["skirt"] = new[] { "裙子！裙子！", "风、风要吹起来了——", "快放下来啦。" },
        ["legs"] = new[] { "痒…别摸腿。", "腿腿不是玩具哦。", "再摸就踢你了。" },
        ["feet"] = new[] { "鞋子会掉的！", "脚、脚底不行…", "凉凉的。" },
        ["waist"] = new[] { "腰很怕痒的。", "别戳腰呀。", "嗯？要量腰围吗？" },
        ["chest"] = new[] { "衣服要皱了啦。", "别一直戳这里…", "这里不行哦。" },
        ["tail"] = new[] { "尾巴的开关在这里哦。", "别、别拽尾巴…", "尾巴不是把手哦。" },
    };

    /// <summary>互动 voice event 的中文名（日志 / 截图验收用）。</summary>
    private static string DescribeInteractionEvent(string voiceEvent) => voiceEvent switch
    {
        "pat_head" => "摸头",
        "face_cycle" => "点脸换表情",
        "pinch" => "捏脸",
        "tickle" => "挠痒",
        "protect" => "护住",
        "hand" => "点手",
        "skirt" => "裙子",
        "legs" => "腿",
        "feet" => "脚",
        "waist" => "腰",
        "chest" => "胸口",
        "tail" => "尾巴",
        _ => voiceEvent,
    };

    /// <summary>运行时热区互动发生（可能在后台线程）→ 切 UI 线程挑台词说话。</summary>
}
