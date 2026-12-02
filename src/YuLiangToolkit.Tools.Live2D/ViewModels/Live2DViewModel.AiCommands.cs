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
    // ---------- 测试连接 / 命令实现 ----------

    /// <summary>「测试连接」结果文案（成功：模型 / 耗时；失败：中文原因）。</summary>
    public string AiTestResultText
    {
        get => _aiTestResultText;
        private set => Set(ref _aiTestResultText, value);
    }

    /// <summary>测试 DeepSeek 连通性（只发一条极短请求，不写聊天记录）。</summary>
    private async Task TestAiConnectionAsync()
    {
        AiTestResultText = "正在测试连接…";
        try
        {
            var result = await Session.TestAiConnectionAsync();
            AiTestResultText = result.Ok
                ? $"连接成功：{result.Message}（{result.LatencyMs} ms）"
                : "连接失败：" + result.Message;
            Log("AI 连接测试：" + AiTestResultText);
        }
        catch (Exception ex)
        {
            AiTestResultText = "连接失败：" + ex.Message;
            Log("AI 连接测试异常：" + ex.Message);
        }
    }

    /// <summary>清空 AI 聊天记录（好感度不动）。</summary>
    private void ClearAiConversation()
    {
        try
        {
            Session.ClearAiConversation();
            OnPropertyChanged(nameof(AiStatusSummaryText));
            OnPropertyChanged(nameof(AiTodayTokensText));
            Log("AI：聊天记录已清空（好感度不变）");
        }
        catch (Exception ex)
        {
            Log("清空 AI 聊天记录失败：" + ex.Message);
        }
    }

    /// <summary>好感度重置为 50。</summary>
    private void ResetAiAffection()
    {
        try
        {
            Session.ResetAiAffection();
            OnPropertyChanged(nameof(AiAffectionValue));
            OnPropertyChanged(nameof(AiMoodText));
            Log("AI：好感度已重置为 50");
        }
        catch (Exception ex)
        {
            Log("重置好感度失败：" + ex.Message);
        }
    }

    /// <summary>建好 AI 设置卡的下拉选项（思考强度 / 人格 / 称呼 / 自称）并按配置选中。</summary>
    private void BuildAiOptions()
    {
        AiThinkingOptions.Clear();
        for (var i = 0; i < AiThinkingLevels.DisplayNames.Count; i++)
        {
            var level = AiThinkingLevels.FromDisplayIndex(i);
            AiThinkingOptions.Add(new OptionItem<string>(AiThinkingLevels.ToConfig(level), AiThinkingLevels.DisplayNames[i]));
        }

        AiPersonaOptions.Clear();
        foreach (var persona in AiPersonaCatalog.Personas)
        {
            AiPersonaOptions.Add(new OptionItem<string>(persona.Id, persona.Name));
        }

        AiAddressOptions.Clear();
        foreach (var preset in AiPersonaCatalog.AddressPresets)
        {
            AiAddressOptions.Add(new OptionItem<string>(preset, preset));
        }

        AiSelfOptions.Clear();
        foreach (var preset in AiPersonaCatalog.SelfPresets)
        {
            AiSelfOptions.Add(new OptionItem<string>(preset, preset));
        }

        ResyncAiSelections();
    }

    /// <summary>
    /// 把下拉选中项重新对齐到当前配置（首次构造 / 「重建配置」原地改回默认值后用）；
    /// 同时让 API Key 明文缓存在下次读取时重新从会话里解密。
    /// </summary>
    private void ResyncAiSelections()
    {
        _selectedAiThinking = OptionItem<string>.Find(
                                  AiThinkingOptions,
                                  AiThinkingLevels.ToConfig(AiThinkingLevels.FromConfig(Cfg.AiThinkingLevel)))
                              ?? AiThinkingOptions.FirstOrDefault();

        var personaId = string.IsNullOrWhiteSpace(Cfg.AiPersonaId) ? AiPersonaCatalog.Personas[0].Id : Cfg.AiPersonaId;
        _selectedAiPersona = OptionItem<string>.Find(AiPersonaOptions, personaId) ?? AiPersonaOptions.FirstOrDefault();
        _selectedAiAddress = OptionItem<string>.Find(AiAddressOptions, Cfg.AiAddressPreset) ?? AiAddressOptions.FirstOrDefault();
        _selectedAiSelf = OptionItem<string>.Find(AiSelfOptions, Cfg.AiSelfPreset) ?? AiSelfOptions.FirstOrDefault();

        _aiApiKeyLoaded = false;
        _aiApiKeyCache = null;

        OnPropertyChanged(nameof(SelectedAiThinking));
        OnPropertyChanged(nameof(SelectedAiPersona));
        OnPropertyChanged(nameof(SelectedAiAddress));
        OnPropertyChanged(nameof(SelectedAiSelf));
    }

    /// <summary>
    /// 重新从会话 / 配置里解一次 API Key 明文。
    /// 页面首次加载时密码框可能比 <see cref="Live2DSession.Activate"/> 先 Loaded（那时会话还没拿到 ViewModel，
    /// 解密只能读到空串），页面 Loaded 后再调一次这里，设置卡状态才是对的。
    /// </summary>
    public void ReloadAiApiKey()
    {
        _aiApiKeyLoaded = false;
        _aiApiKeyCache = null;
        OnPropertyChanged(nameof(AiApiKey));
        OnPropertyChanged(nameof(AiKeyMaskText));
    }

    // ===================== 🍙 养成：饥饿 · 金币 · 每日任务（投喂） =====================
    //
    // 配置全部落在 Live2DConfig 的 Pet* 属性里（自动保存）；setter 改完都调 Session.ApplyCareSettings()，
    // 让养成服务立刻按新规则结算。饱食度 / 金币 / 饭团库存 / 今日任务进度存在
    // Data\live2d\care-state.json（用户数据，不进配置导出），界面只负责展示与改规则。
    //
    // 时间流逝：会话每 2 秒调一次 Care.Tick（掉饱食度、跨天重置每日任务）并触发 StateChanged，
    // 这里在 OnCareStateChanged 里一次性刷新数值 / 两列行（事件在 UI 线程触发）。
}
