using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Tools.Live2D.Ai;
using YuLiangToolkit.Tools.Live2D.Audio;
using YuLiangToolkit.Tools.Live2D.Speech;
using YuLiangToolkit.Tools.Live2D.Interop;
using YuLiangToolkit.Tools.Live2D.Mocap;
using YuLiangToolkit.Tools.Live2D.Model;
using YuLiangToolkit.Tools.Live2D.Play;
using YuLiangToolkit.Tools.Live2D.Rendering;
using YuLiangToolkit.Tools.Live2D.Views;

namespace YuLiangToolkit.Tools.Live2D.ViewModels;


public sealed partial class Live2DViewModel
{
    /// <summary>离线轻对话：关键词 → 回复（后续接 LLM 时替换 <see cref="PickChatReply"/> 即可）。</summary>
    private static readonly (string[] Keys, string[] Replies)[] ChatReplyRules =
    {
        (new[] { "你好", "嗨", "hi", "hello", "早上好", "晚上好", "在吗", "在不在" },
            new[] { "在的在的～主人叫我有什么事呀？", "嗨嗨～我一直在这里等你喔。" }),
        (new[] { "累", "困", "疲惫", "加班", "辛苦" },
            new[] { "辛苦啦～过来让我给你揉揉肩，先休息一下嘛。", "累了就靠一会儿吧，我安安静静陪着你。" }),
        (new[] { "开心", "高兴", "好耶", "哈哈", "太好了" },
            new[] { "嘿嘿，主人开心我就开心～", "好耶！那今天一定是顺利的一天！" }),
        (new[] { "难过", "伤心", "不开心", "郁闷", "烦" },
            new[] { "抱抱…不开心的事先放一放，我陪着你。", "别难过嘛，我把我最喜欢的星星分你一颗。" }),
        (new[] { "晚安", "睡了", "睡觉", "困了" },
            new[] { "晚安，做个好梦～梦里也要有我喔。", "去睡吧，我会帮你把今天收好尾巴的～" }),
        (new[] { "喜欢你", "爱你", "喜欢我", "么么", "亲亲" },
            new[] { "唔…我也最喜欢主人啦！…才没有害羞呢。", "诶嘿嘿，这种话…要小声一点说啦。" }),
        (new[] { "吃", "饿", "饭" },
            new[] { "要按时吃饭喔～我去给主人倒杯水！", "饿着肚子可不行，快去吃点东西嘛。" }),
        (new[] { "唱歌", "音乐", "听歌" },
            new[] { "要不要我给你哼一段？…先放首歌给我听嘛。", "音乐响起来的时候，我会忍不住轻轻晃～" }),
        (new[] { "摸头", "摸摸", "头" },
            new[] { "诶嘿…摸头会让我变笨的啦…再摸一下也不是不行。", "唔…好舒服，再多摸一会儿也可以喔。" }),
        (new[] { "工作", "上班", "学习", "写代码", "加班" },
            new[] { "工作再忙也要记得站起来活动一下喔，我在这里陪你。", "主人加油！写完这一段我们就休息一下好不好？" }),
    };

    /// <summary>未知输入的随机软妹回复。</summary>
    private static readonly string[] SoftFallbackReplies =
    {
        "唔…这样呀，那主人想听听我的想法吗？",
        "诶嘿嘿，我好像没太听懂，但我会认真听的～",
        "和主人聊天真开心，再多说一点嘛。",
        "唔…让我想想…算了，先抱一下再说！",
        "主人说的我都记在小本本上啦。",
        "好像很有趣的样子！然后呢然后呢？",
        "嘿嘿，不管说什么，我都在认真听喔。",
        "这个嘛…我可能需要一点点提示～",
        "主人今天话变多了，是不是心情不错呀？",
        "嗯嗯，我在呢，继续说嘛～",
        "要不要喝口水休息一下？我陪你慢慢聊。",
        "虽然不太懂，但是和主人在一起就很开心！",
    };

    /// <summary>随机说一句用的台词池。</summary>
    private static readonly string[] RandomSpeechLines =
    {
        "你好呀～",
        "今天也要开心喔！",
        "主人辛苦啦，休息一下嘛。",
        "抱抱～",
        "晚安，做个好梦。",
        "想我了吗？",
        "诶嘿，突然想和主人说说话～",
        "我刚刚在窗边看到一只小鸟飞过去了。",
        "要不要听我哼首歌呀？",
        "主人在忙什么呢？",
    };

    /// <summary>预设台词（界面按钮 + 自检共用）。</summary>
    public static IReadOnlyList<string> PresetSpeechLines { get; } = new[]
    {
        "你好呀",
        "今天也要开心喔",
        "主人辛苦啦",
        "抱抱～",
        "晚安，做个好梦",
        "想我了吗？",
    };

    /// <summary>从池子里随机挑一句台词。</summary>
    public static string PickRandomSpeechLine()
    {
        var pool = new List<string>(PresetSpeechLines);
        pool.AddRange(SoftFallbackReplies);
        return pool[Random.Shared.Next(pool.Count)];
    }

    /// <summary>按关键词挑一句回复（离线，不联网）。</summary>
    private static string PickChatReply(string userText)
    {
        foreach (var rule in ChatReplyRules)
        {
            foreach (var key in rule.Keys)
            {
                if (userText.Contains(key, StringComparison.OrdinalIgnoreCase))
                {
                    return rule.Replies[Random.Shared.Next(rule.Replies.Length)];
                }
            }
        }
        return SoftFallbackReplies[Random.Shared.Next(SoftFallbackReplies.Length)];
    }

    /// <summary>重新枚举语音（语音服务重启 / 首次为空的兜底）。</summary>
    public void ReloadVoices()
    {
        _voicesLoaded = false;
        EnsureVoicesLoaded();
    }

    private void EnsureVoicesLoaded()
    {
        if (_voicesLoaded) return;

        try
        {
            var voices = TtsService.GetVoices();
            VoiceOptions.Clear();
            foreach (var voice in voices)
            {
                var label = voice.DisplayName;
                if (!string.IsNullOrWhiteSpace(voice.Language) || !string.IsNullOrWhiteSpace(voice.Gender))
                {
                    label += "（" + (voice.Language ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(voice.Gender)) label += " · " + voice.Gender.Trim();
                    label += "）";
                }
                VoiceOptions.Add(new OptionItem<string>(voice.Id, label));
            }

            if (VoiceOptions.Count == 0)
            {
                SpeechVoiceError = "系统没找到可用语音（Windows 可能没装中文 TTS 语音包）";
                _voicesLoaded = true;
                return;
            }

            SpeechVoiceError = "";
            _voicesLoaded = true;

            // 默认选中：配置里的语音 → 第一个中文女声 → 第一个
            var preferred = VoiceOptions.FirstOrDefault(option =>
                    !string.IsNullOrWhiteSpace(Cfg.SpeechVoiceId) &&
                    string.Equals(option.Value, Cfg.SpeechVoiceId, StringComparison.Ordinal))
                ?? VoiceOptions.FirstOrDefault(option =>
                    option.Label.Contains("中文", StringComparison.OrdinalIgnoreCase) &&
                    option.Label.Contains("女", StringComparison.OrdinalIgnoreCase))
                ?? VoiceOptions[0];

            if (!ReferenceEquals(_selectedVoice, preferred))
            {
                _selectedVoice = preferred;
                OnPropertyChanged(nameof(SelectedVoice));
            }
        }
        catch (Exception ex)
        {
            SpeechVoiceError = "语音枚举失败：" + ex.Message;
            _voicesLoaded = true;
        }
    }

    /// <summary>页面 100ms 定时器调用：刷新语音列表 / 说话状态 / 嘴型。</summary>
    public void RefreshSpeechStatus()
    {
        EnsureVoicesLoaded();

        var session = Session;
        IsSpeaking = session.IsSpeaking;
        SpeechMouthOpen = session.SpeechMouthOpen;

        if (IsSpeaking)
        {
            SpeechStatusText = $"正在说话…（嘴型 {SpeechMouthOpen:0.00}）";
        }
        else if (!Cfg.SpeechEnabled)
        {
            SpeechStatusText = SpeechBubbleEnabled
                ? "语音已关闭 · 说话只显示气泡（不出声、不联网）"
                : "语音与气泡都已关闭";
        }
        else if (!string.IsNullOrWhiteSpace(session.SpeechLastError))
        {
            SpeechStatusText = "语音出错：" + session.SpeechLastError;
        }
        else if (!string.IsNullOrWhiteSpace(session.LastSpokenText))
        {
            SpeechStatusText = "空闲 · 上次说：" + session.LastSpokenText;
        }
        else
        {
            SpeechStatusText = "还没说话（默认微软 Edge 在线软妹音；只发送文本、不保存音频）";
        }
    }

    /// <summary>说一句（按钮 / 预设台词 / 桌宠菜单 / 调试钩子共用）。</summary>
    public void SpeakText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        SpeakTextCore(text.Trim());
    }

    /// <summary>发送轻对话：先显示用户文字，0.3~0.8 秒后软妹回复并说出来。</summary>
    private void SendChat()
    {
        var text = (SpeechInput ?? "").Trim();
        if (text.Length == 0) return;

        SpeechInput = "";
        AddChatMessage("我", text);
        _ = ReplyToChatAsync(text);
    }

    private async Task ReplyToChatAsync(string userText)
    {
        await Task.Delay(Random.Shared.Next(300, 800));
        var reply = PickChatReply(userText);
        AddChatMessage("大肥鱼", reply);
        SpeakTextCore(reply);
    }

    private void SpeakTextCore(string text)
    {
        try
        {
            Session.SpeakText(text);
            SpeechStatusText = "正在说：" + text;
            StatusText = "说话：" + text;
            Log("说话：" + text);
        }
        catch (Exception ex)
        {
            SpeechStatusText = "说话失败：" + ex.Message;
        }
    }

    private void AddChatMessage(string role, string text)
    {
        ChatMessages.Insert(0, new ChatMessageViewModel(role, text));
        while (ChatMessages.Count > 20) ChatMessages.RemoveAt(ChatMessages.Count - 1);
    }

    /// <summary>外部直接改 Cfg（截图演示钩子 / 校准写入）后把界面全部重绑一遍。</summary>
    public void RefreshAllBindings() => OnPropertyChanged(string.Empty);

    // ===================== 🤖 AI 聊天 · 好感度（DeepSeek） =====================
    //
    // 配置全部落在 Live2DConfig 的 Ai* 属性里（自动保存）；setter 改完都调 Session.ApplyAiSettings()
    // 让会话立刻用新设置重建提示词 / 好感度规则。API Key 明文只在内存里，落盘是 DPAPI 密文。

    /// <summary>DeepSeek API Key（内存明文；清空 = 聊天退化为离线关键词回复）。</summary>
    public string AiApiKey
    {
        get
        {
            if (_aiApiKeyLoaded) return _aiApiKeyCache ?? "";
            _aiApiKeyLoaded = true;
            try
            {
                _aiApiKeyCache = Session.GetAiApiKey() ?? "";
            }
            catch (Exception ex)
            {
                _aiApiKeyCache = "";
                Log("读取 API Key 失败：" + ex.Message);
            }
            return _aiApiKeyCache ?? "";
        }
        set
        {
            var key = (value ?? "").Trim();
            if (string.Equals(AiApiKey, key, StringComparison.Ordinal)) return;

            _aiApiKeyCache = key;
            _aiApiKeyLoaded = true;
            try
            {
                Session.SetAiApiKey(key);
                Log(string.IsNullOrEmpty(key)
                    ? "AI：API Key 已清除（聊天退化为离线关键词回复）"
                    : "AI：API Key 已保存（本机 DPAPI 加密）");
            }
            catch (Exception ex)
            {
                Log("保存 API Key 失败：" + ex.Message);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(AiKeyMaskText));
        }
    }

    /// <summary>API Key 状态提示（已填 / 未填）。</summary>
    public string AiKeyMaskText => string.IsNullOrWhiteSpace(AiApiKey)
        ? "未填 —— 聊天会退化为离线关键词回复"
        : "已保存（DPAPI 加密，本机可用）";

    /// <summary>接口根地址（默认官方 <c>https://api.deepseek.com</c>；走代理 / 中转时改这里）。</summary>
    public string AiBaseUrl
    {
        get => Cfg.AiBaseUrl;
        set
        {
            var text = (value ?? "").Trim();
            if (string.Equals(Cfg.AiBaseUrl, text, StringComparison.Ordinal)) return;
            Cfg.AiBaseUrl = text;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>模型名（默认 <c>deepseek-flash</c>；也可填 <c>deepseek-v4-pro</c>）。</summary>
    public string AiModel
    {
        get => Cfg.AiModel;
        set
        {
            var text = (value ?? "").Trim();
            if (string.Equals(Cfg.AiModel, text, StringComparison.Ordinal)) return;
            Cfg.AiModel = text;
            OnPropertyChanged();
            Session.ApplyAiSettings();
            Log("AI 模型：" + (text.Length == 0 ? "（空，会回退默认）" : text));
        }
    }

    /// <summary>思考强度下拉（值 = 配置里的中文，标签 = 界面文案）。</summary>
    public ObservableCollection<OptionItem<string>> AiThinkingOptions { get; } = new();

    /// <summary>当前思考强度。</summary>
    public OptionItem<string>? SelectedAiThinking
    {
        get => _selectedAiThinking;
        set
        {
            if (!Set(ref _selectedAiThinking, value)) return;
            var text = value?.Value ?? AiThinkingLevels.ToConfig(AiThinkingLevel.Off);
            if (!string.Equals(Cfg.AiThinkingLevel, text, StringComparison.Ordinal))
            {
                Cfg.AiThinkingLevel = text;
                Session.ApplyAiSettings();
            }
            Log("AI 思考强度：" + (value?.Label ?? "关闭"));
        }
    }

    /// <summary>单次回复最大 token（40 ~ 1000，默认 160；越小越省）。</summary>
    public int AiMaxTokens
    {
        get => Math.Clamp(Cfg.AiMaxTokens, 40, 1000);
        set
        {
            var clamped = Math.Clamp(value, 40, 1000);
            if (Cfg.AiMaxTokens == clamped) return;
            Cfg.AiMaxTokens = clamped;
            Session.ApplyAiSettings();
            // 只有输入本身合法才回刷界面：否则用户删到一半（如「1」被夹成 40）会被强行改写，
            // 根本没法把 160 重新打进去。
            if (clamped == value) OnPropertyChanged();
        }
    }

    /// <summary>带多少轮历史对话（0 ~ 20，默认 6；越大越费 token）。</summary>
    public int AiHistoryTurns
    {
        get => Math.Clamp(Cfg.AiHistoryTurns, 0, 20);
        set
        {
            var clamped = Math.Clamp(value, 0, 20);
            if (Cfg.AiHistoryTurns == clamped) return;
            Cfg.AiHistoryTurns = clamped;
            Session.ApplyAiSettings();
            if (clamped == value) OnPropertyChanged();
        }
    }

    /// <summary>人格预设下拉（值 = 人格 Id，标签 = 人格名）。</summary>
    public ObservableCollection<OptionItem<string>> AiPersonaOptions { get; } = new();

    /// <summary>当前人格预设。</summary>
    public OptionItem<string>? SelectedAiPersona
    {
        get => _selectedAiPersona;
        set
        {
            if (!Set(ref _selectedAiPersona, value)) return;
            var id = value?.Value ?? AiPersonaCatalog.Personas[0].Id;
            if (!string.Equals(Cfg.AiPersonaId, id, StringComparison.Ordinal))
            {
                Cfg.AiPersonaId = id;
                Session.ApplyAiSettings();
            }
            Log("AI 人格：" + (value?.Label ?? AiPersonaCatalog.Personas[0].Name));
        }
    }

    /// <summary>人格补充（可选，最多取前 200 字；会拼在人格预设后面）。</summary>
    public string AiPersonaCustom
    {
        get => Cfg.AiPersonaCustom;
        set
        {
            var text = value ?? "";
            if (string.Equals(Cfg.AiPersonaCustom, text, StringComparison.Ordinal)) return;
            Cfg.AiPersonaCustom = text;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>用户称呼预设下拉（值 = 称呼本身）。</summary>
    public ObservableCollection<OptionItem<string>> AiAddressOptions { get; } = new();

    /// <summary>当前用户称呼预设。</summary>
    public OptionItem<string>? SelectedAiAddress
    {
        get => _selectedAiAddress;
        set
        {
            if (!Set(ref _selectedAiAddress, value)) return;
            var text = value?.Value ?? AiPersonaCatalog.AddressPresets[0];
            if (!string.Equals(Cfg.AiAddressPreset, text, StringComparison.Ordinal))
            {
                Cfg.AiAddressPreset = text;
                Session.ApplyAiSettings();
            }
            Log("AI 称呼：" + text);
        }
    }

    /// <summary>自定义用户称呼（非空时优先于预设）。</summary>
    public string AiAddressCustom
    {
        get => Cfg.AiAddressCustom;
        set
        {
            var text = value ?? "";
            if (string.Equals(Cfg.AiAddressCustom, text, StringComparison.Ordinal)) return;
            Cfg.AiAddressCustom = text;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>桌宠自称预设下拉（值 = 自称本身）。</summary>
    public ObservableCollection<OptionItem<string>> AiSelfOptions { get; } = new();

    /// <summary>当前桌宠自称预设。</summary>
    public OptionItem<string>? SelectedAiSelf
    {
        get => _selectedAiSelf;
        set
        {
            if (!Set(ref _selectedAiSelf, value)) return;
            var text = value?.Value ?? AiPersonaCatalog.SelfPresets[0];
            if (!string.Equals(Cfg.AiSelfPreset, text, StringComparison.Ordinal))
            {
                Cfg.AiSelfPreset = text;
                Session.ApplyAiSettings();
            }
            Log("AI 自称：" + text);
        }
    }

    /// <summary>自定义桌宠自称（非空时优先于预设）。</summary>
    public string AiSelfCustom
    {
        get => Cfg.AiSelfCustom;
        set
        {
            var text = value ?? "";
            if (string.Equals(Cfg.AiSelfCustom, text, StringComparison.Ordinal)) return;
            Cfg.AiSelfCustom = text;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }
}
