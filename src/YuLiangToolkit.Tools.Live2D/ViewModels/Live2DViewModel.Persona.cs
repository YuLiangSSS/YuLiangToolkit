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
    // ---------- 人格属性（7 个勾选项；值统一落在 Cfg.AiAttributes 的逗号分隔字符串里） ----------

    /// <summary>属性：容易害羞。</summary>
    public bool AiAttrShy
    {
        get => GetAiAttribute(0);
        set => SetAiAttribute(0, value, nameof(AiAttrShy));
    }

    /// <summary>属性：爱吃醋。</summary>
    public bool AiAttrJealous
    {
        get => GetAiAttribute(1);
        set => SetAiAttribute(1, value, nameof(AiAttrJealous));
    }

    /// <summary>属性：黏人。</summary>
    public bool AiAttrClingy
    {
        get => GetAiAttribute(2);
        set => SetAiAttribute(2, value, nameof(AiAttrClingy));
    }

    /// <summary>属性：爱撒娇。</summary>
    public bool AiAttrCute
    {
        get => GetAiAttribute(3);
        set => SetAiAttribute(3, value, nameof(AiAttrCute));
    }

    /// <summary>属性：傲娇口癖。</summary>
    public bool AiAttrTsundere
    {
        get => GetAiAttribute(4);
        set => SetAiAttribute(4, value, nameof(AiAttrTsundere));
    }

    /// <summary>属性：容易生气。</summary>
    public bool AiAttrGrumpy
    {
        get => GetAiAttribute(5);
        set => SetAiAttribute(5, value, nameof(AiAttrGrumpy));
    }

    /// <summary>属性：爱夸奖。</summary>
    public bool AiAttrPraise
    {
        get => GetAiAttribute(6);
        set => SetAiAttribute(6, value, nameof(AiAttrPraise));
    }

    /// <summary>读某个属性是否已勾选。</summary>
    private bool GetAiAttribute(int index) => ParseAiAttributes().Contains(AiPersonaCatalog.AttributeOptions[index]);

    /// <summary>勾选 / 取消某个属性：重建逗号分隔字符串写回配置。</summary>
    private void SetAiAttribute(int index, bool value, string propertyName)
    {
        var attribute = AiPersonaCatalog.AttributeOptions[index];
        var items = ParseAiAttributes();
        if (items.Contains(attribute) == value) return;

        if (value) items.Add(attribute);
        else items.Remove(attribute);

        Cfg.AiAttributes = string.Join(",", items);
        OnPropertyChanged(propertyName);
        Session.ApplyAiSettings();
    }

    /// <summary>把配置里的逗号分隔属性串解析成列表（去空 / 去重）。</summary>
    private List<string> ParseAiAttributes()
        => (Cfg.AiAttributes ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>自由「自我设定 / 背景 / 人格约束」（会拼进系统提示词；空 = 默认设定）。</summary>
    public string AiCustomSetting
    {
        get => Cfg.AiCustomSetting;
        set
        {
            var text = value ?? "";
            if (string.Equals(Cfg.AiCustomSetting, text, StringComparison.Ordinal)) return;
            Cfg.AiCustomSetting = text;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    // ---------- 回复表现 ----------

    /// <summary>AI 回复是否朗读（TTS 语音 + 气泡；关掉只显示文字）。</summary>
    public bool AiSpeakReply
    {
        get => Cfg.AiSpeakReply;
        set
        {
            if (Cfg.AiSpeakReply == value) return;
            Cfg.AiSpeakReply = value;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>是否让 AI 回复联动表情 / 动作（害羞脸红、生气黑脸、比心挥手；关掉只说话）。</summary>
    public bool AiMoodEffects
    {
        get => Cfg.AiMoodEffects;
        set
        {
            if (Cfg.AiMoodEffects == value) return;
            Cfg.AiMoodEffects = value;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>显示桌宠时自动打开聊天窗（默认开；不想每次都弹就关掉）。</summary>
    public bool AiChatAutoOpen
    {
        get => Cfg.AiChatAutoOpen;
        set
        {
            if (Cfg.AiChatAutoOpen == value) return;
            Cfg.AiChatAutoOpen = value;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    // ---------- 好感度数值 / 情绪 ----------

    /// <summary>当前好感度（0 ~ 100；手动滑杆 / 自然模式聊天涨掉都走这里）。</summary>
    public double AiAffectionValue
    {
        get
        {
            try { return Session.AiChat?.Affection.Value ?? 50; }
            catch { return 50; }
        }
        set
        {
            // 拖滑杆 → 写会话；会话同步发的 AiChatStateChanged 会再来回写数值。
            // 这里用标志把那次回写挡掉，避免「四舍五入 / 夹取后的值」在拖动中途把滑杆抢回去抖动。
            if (_aiAffectionUpdating) return;
            _aiAffectionUpdating = true;
            try
            {
                Session.SetAiAffection(value);
            }
            catch (Exception ex)
            {
                Log("设置好感度失败：" + ex.Message);
            }
            finally
            {
                _aiAffectionUpdating = false;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiMoodText));
            OnPropertyChanged(nameof(AiMood));
        }
    }

    /// <summary>好感度对应的情绪档位文案（生气 / 闹别扭 / 平常 / 开心 / 心动）。</summary>
    public string AiMoodText
    {
        get
        {
            try { return Session.AiChat?.Affection.MoodText ?? "平常"; }
            catch { return "平常"; }
        }
    }

    /// <summary>情绪档位枚举（给粉色试管配色用：心动更粉、生气偏灰粉）。</summary>
    public AiMood AiMood
    {
        get
        {
            try { return Session.AiChat?.Affection.Mood ?? AiMood.Normal; }
            catch { return AiMood.Normal; }
        }
    }

    /// <summary>好感度规则的一句话说明（自然模式显示涨 / 掉速度；手动模式说明只有自己拖）。</summary>
    public string AiAffectionHint
    {
        get
        {
            if (Cfg.AiAffectionLocked) return "已锁定：聊天 / 吃饭 / 掉值都不会改好感度，只有手动拖滑杆能改。";
            if (!Cfg.AiAffectionNatural) return "手动模式：数值只有你自己拖，聊天和时间都不会改它。";

            var text = $"自然模式：每聊一轮 +{AiAffectionGainPerChat:0.0}（每天最多 +15），" +
                       $"{AiAffectionDecayAfterHours:0.#} 小时不聊 -{AiAffectionDecayPerDay:0.#}";
            if (Cfg.AiAffectionModelDelta) text += "；模型给出的变化（-3 ~ +3）也计入";
            if (Cfg.AiAffectionFloorEnabled) text += $"；最低不低于 {AiAffectionFloor:0.#}";
            return text + "。";
        }
    }

    /// <summary>会话的一句话状态（就绪 / 正在思考 / 离线模式 / 出错）。</summary>
    public string AiStatusSummaryText
    {
        get
        {
            try { return Session.AiStatusSummaryText; }
            catch { return "AI 未就绪"; }
        }
    }

    /// <summary>今日 token 消耗（帮用户控制成本）。</summary>
    public string AiTodayTokensText
    {
        get
        {
            try { return $"今日约 {Session.AiTodayTokens} token"; }
            catch { return "今日约 0 token"; }
        }
    }

    // ---------- 好感度自然模式设置 ----------

    /// <summary>自然模式：聊得多涨、长时间不聊掉；关掉 = 纯手动拖数值。</summary>
    public bool AiAffectionNatural
    {
        get => Cfg.AiAffectionNatural;
        set
        {
            if (Cfg.AiAffectionNatural == value) return;
            Cfg.AiAffectionNatural = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    /// <summary>锁定好感度：聊天 / 吃饭 / 掉值都不再改变它，只有手动滑杆能改（方便保持某个状态）。</summary>
    public bool AiAffectionLocked
    {
        get => Cfg.AiAffectionLocked;
        set
        {
            if (Cfg.AiAffectionLocked == value) return;
            Cfg.AiAffectionLocked = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
            Log(value
                ? "AI：好感度已锁定（聊天 / 吃饭 / 掉值都不改，只有手动滑杆能改）"
                : "AI：好感度锁定已解除");
        }
    }

    /// <summary>自然模式下是否启用好感度兜底（最低不掉破设定值）。</summary>
    public bool AiAffectionFloorEnabled
    {
        get => Cfg.AiAffectionFloorEnabled;
        set
        {
            if (Cfg.AiAffectionFloorEnabled == value) return;
            Cfg.AiAffectionFloorEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    /// <summary>好感度兜底数值（0 ~ 100，默认 20）。</summary>
    public double AiAffectionFloor
    {
        get => Math.Clamp(Cfg.AiAffectionFloor, 0, 100);
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (Math.Abs(Cfg.AiAffectionFloor - clamped) < 0.05) return;
            Cfg.AiAffectionFloor = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    /// <summary>每聊一轮涨多少（0.2 ~ 3，默认 1.0；每天最多涨 15）。</summary>
    public double AiAffectionGainPerChat
    {
        get => Math.Clamp(Cfg.AiAffectionGainPerChat, 0.2, 3);
        set
        {
            var clamped = Math.Clamp(value, 0.2, 3);
            if (Math.Abs(Cfg.AiAffectionGainPerChat - clamped) < 0.05) return;
            Cfg.AiAffectionGainPerChat = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    /// <summary>每个不聊周期掉多少（0 ~ 20，默认 3）。</summary>
    public double AiAffectionDecayPerDay
    {
        get => Math.Clamp(Cfg.AiAffectionDecayPerDay, 0, 20);
        set
        {
            var clamped = Math.Clamp(value, 0, 20);
            if (Math.Abs(Cfg.AiAffectionDecayPerDay - clamped) < 0.05) return;
            Cfg.AiAffectionDecayPerDay = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    /// <summary>多久不聊算一个掉值周期（小时，1 ~ 240，默认 24）。</summary>
    public double AiAffectionDecayAfterHours
    {
        get => Math.Clamp(Cfg.AiAffectionDecayAfterHours, 1, 240);
        set
        {
            var clamped = Math.Clamp(value, 1, 240);
            if (Math.Abs(Cfg.AiAffectionDecayAfterHours - clamped) < 0.05) return;
            Cfg.AiAffectionDecayAfterHours = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    /// <summary>是否让模型给出的好感度变化（-3 ~ +3）参与自然模式涨跌。</summary>
    public bool AiAffectionModelDelta
    {
        get => Cfg.AiAffectionModelDelta;
        set
        {
            if (Cfg.AiAffectionModelDelta == value) return;
            Cfg.AiAffectionModelDelta = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AiAffectionHint));
            Session.ApplyAiSettings();
        }
    }

    // ---------- 主动聊天 ----------

    /// <summary>是否允许桌宠主动搭话（按设定间隔随机）。</summary>
    public bool AiProactiveEnabled
    {
        get => Cfg.AiProactiveEnabled;
        set
        {
            if (Cfg.AiProactiveEnabled == value) return;
            Cfg.AiProactiveEnabled = value;
            OnPropertyChanged();
            Session.ApplyAiSettings();
            Log(value ? "AI 主动聊天：开启" : "AI 主动聊天：关闭");
        }
    }

    /// <summary>主动搭话间隔（分钟，3 ~ 360，默认 20）。</summary>
    public double AiProactiveIntervalMinutes
    {
        get => Math.Clamp(Cfg.AiProactiveIntervalMinutes, 3, 360);
        set
        {
            var clamped = Math.Clamp(value, 3, 360);
            if (Math.Abs(Cfg.AiProactiveIntervalMinutes - clamped) < 0.05) return;
            Cfg.AiProactiveIntervalMinutes = clamped;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>用户很久没回时，桌宠是否主动撒娇 / 求陪。</summary>
    public bool AiIdleReminderEnabled
    {
        get => Cfg.AiIdleReminderEnabled;
        set
        {
            if (Cfg.AiIdleReminderEnabled == value) return;
            Cfg.AiIdleReminderEnabled = value;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }

    /// <summary>「很久没回」的门限（分钟，1 ~ 720，默认 10）。</summary>
    public double AiIdleSilenceMinutes
    {
        get => Math.Clamp(Cfg.AiIdleSilenceMinutes, 1, 720);
        set
        {
            var clamped = Math.Clamp(value, 1, 720);
            if (Math.Abs(Cfg.AiIdleSilenceMinutes - clamped) < 0.05) return;
            Cfg.AiIdleSilenceMinutes = clamped;
            OnPropertyChanged();
            Session.ApplyAiSettings();
        }
    }
}
