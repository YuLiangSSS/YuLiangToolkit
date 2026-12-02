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
    private void BuildArmParameters(ModelRuntime runtime)
    {
        ClearArmParameters();
        try
        {
            var model = runtime.Model;
            var display = runtime.Display;

            void Add(ObservableCollection<ArmParameterRowViewModel> target, string id)
            {
                var parameter = model.FindParameter(id);
                if (parameter is null) return;

                string? name = null;
                if (display is not null && display.ParameterNames.TryGetValue(id, out var foundName))
                {
                    name = foundName;
                }

                var row = new ArmParameterRowViewModel(parameter, name);
                SubscribeModuleRow("arms", row);
                target.Add(row);
                _armRows.Add(row);
            }

            foreach (var id in LeftArmIds) Add(LeftArmParameters, id);
            foreach (var id in RightArmIds) Add(RightArmParameters, id);
            foreach (var id in ShoulderIds) Add(ShoulderParameters, id);
        }
        catch (Exception ex)
        {
            ActionStatusText = "手臂参数读取失败：" + ex.Message;
        }
    }

    private void ClearArmParameters()
    {
        LeftArmParameters.Clear();
        RightArmParameters.Clear();
        ShoulderParameters.Clear();
        _armRows.Clear();
    }

    /// <summary>页面 100ms 定时器调用：刷新手臂滑杆到模型真实值（动作播放时会覆盖手动值）。</summary>
    public void RefreshArmValues()
    {
        foreach (var row in _armRows) row.RefreshFromModel();
        foreach (var row in _bodyRows) row.RefreshFromModel();
    }

    // ===================== 参数固定 / 预设（面部 / 身体 / 手臂通用） =====================

    private readonly List<FaceParameterRowViewModel> _bodyRows = new();
    private string _bodyTestSummaryText = "模型加载后显示可调参数";

    /// <summary>身体测试卡参数行（身体主轴 / 位移 / 头部角度 / 腰 / 腿，来自晃动控制器的受管参数表）。</summary>
    public ObservableCollection<FaceParameterRowViewModel> BodyTestParameters { get; } = new();

    /// <summary>身体测试卡参数统计文本。</summary>
    public string BodyTestSummaryText
    {
        get => _bodyTestSummaryText;
        private set => Set(ref _bodyTestSummaryText, value);
    }

    private void BuildBodyTestParameters(ModelRuntime runtime)
    {
        ClearBodyTestParameters();
        try
        {
            var model = runtime.Model;
            var display = runtime.Display;

            foreach (var id in BodySwayController.ManagedParameterIds)
            {
                var parameter = model.FindParameter(id);
                if (parameter is null) continue;

                string? name = null;
                if (display is not null && display.ParameterNames.TryGetValue(id, out var foundName))
                {
                    name = foundName;
                }

                var row = new FaceParameterRowViewModel(parameter, name);
                SubscribeModuleRow("body", row);
                BodyTestParameters.Add(row);
                _bodyRows.Add(row);
            }

            BodyTestSummaryText = $"{_bodyRows.Count} 个身体参数（身体主轴 / 位移 / 头部角度 / 腰 / 腿）";
        }
        catch (Exception ex)
        {
            BodyTestSummaryText = "身体参数读取失败：" + ex.Message;
        }
    }

    private void ClearBodyTestParameters()
    {
        BodyTestParameters.Clear();
        _bodyRows.Clear();
        BodyTestSummaryText = "模型加载后显示可调参数";
    }

    /// <summary>按模块订阅行值变化（模型重建时旧行连同订阅一起被丢弃）。</summary>
    private void SubscribeModuleRow(string group, ObservableObject row)
    {
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IParameterRowViewModel.Value)) return;
            if (row is not IParameterRowViewModel parameterRow) return;

            // ⚠ 外部驱动的值变化（RefreshFromModel 的模型回读：晃动点头 / 动捕 / 眼控 / 待机写完参数后
            //    100ms 刷新到滑杆上）绝不能进下面的锁定 / 自动钉住逻辑 —— 否则晃动每写一次头部参数，
            //    100ms 内就会被当成「用户拖了滑杆」钉回固定参数层，渲染层永远拿到钉死的旧值
            //   （用户实测：摇一摇 / 前后摇头不动，反复点锁才能看到参数跳变）。
            if (parameterRow.IsApplyingExternalValue) return;

            // 面部行按 头部 / 眼睛 / 嘴 / 舌头 四个分组分别进各自的锁定层（每组独立可锁）
            var runtimeGroup = group == "face" ? FaceRowRuntimeGroup((FaceParameterRowViewModel)row) : group;

            if (IsGroupLocked(runtimeGroup))
            {
                Runtime?.SetParameterOverride(runtimeGroup, parameterRow.Id, (float)parameterRow.Value);
                return;
            }

            // 头部转动滑杆（未锁定）：**用户拖动 / 预设写入**即自动钉住该角度（眼控 / 待机都盖不动），
            // 双击回默认值时自动解除、恢复眼睛跟随；开摇一摇 / 身体晃动时会先放开这层钉住
            //（见 ShakeSway / BodySwayEnabled），让晃动的点头能驱动头部。其它面部参数维持原语义（不锁定就不钉）。
            if (runtimeGroup == "faceHead")
            {
                var runtime = Runtime;
                if (runtime is null) return;
                if (Math.Abs(parameterRow.Value - parameterRow.DefaultValue) < 1e-4)
                {
                    runtime.ClearParameterOverride("head", parameterRow.Id);
                }
                else
                {
                    runtime.SetParameterOverride("head", parameterRow.Id, (float)parameterRow.Value);
                }
            }
        };
    }

    /// <summary>面部行 → 运行时锁定层分组（头部 / 眼睛 / 嘴 / 舌头四组分别可锁）。</summary>
    private static string FaceRowRuntimeGroup(FaceParameterRowViewModel row)
    {
        if (FaceHeadIds.Contains(row.Id)) return "faceHead";
        if (FaceEyeIds.Contains(row.Id)) return "faceEye";
        if (FaceMouthIds.Contains(row.Id)) return "faceMouth";
        return "faceTongue";
    }

    private IEnumerable<IParameterRowViewModel> RowsFor(string group) => group switch
    {
        "face" => _faceRows,
        "faceHead" => FaceHeadParameters,
        "faceEye" => FaceEyeParameters,
        "faceMouth" => FaceMouthParameters,
        "faceTongue" => FaceTongueParameters,
        "body" => _bodyRows,
        "arms" => _armRows,
        _ => Enumerable.Empty<IParameterRowViewModel>(),
    };

    private bool IsGroupLocked(string group) => group switch
    {
        "faceHead" => Cfg.FaceHeadOverrideEnabled,
        "faceEye" => Cfg.FaceEyeOverrideEnabled,
        "faceMouth" => Cfg.FaceMouthOverrideEnabled,
        "faceTongue" => Cfg.FaceTongueOverrideEnabled,
        "body" => Cfg.BodyOverrideEnabled,
        "arms" => Cfg.ArmOverrideEnabled,
        _ => false,   // 旧 "face" 整卡组已拆分，不再有锁定态
    };

    private void SetGroupLock(string group, bool enabled)
    {
        switch (group)
        {
            case "face":
                // 「应用预设」= 整套面部固定还原：四个分组一起锁（头部组锁了会盖掉晃动点头，属预期）
                FaceHeadOverrideEnabled = true;
                FaceEyeOverrideEnabled = true;
                FaceMouthOverrideEnabled = true;
                FaceTongueOverrideEnabled = true;
                break;
            case "body": BodyOverrideEnabled = enabled; break;
            case "arms": ArmOverrideEnabled = enabled; break;
        }
    }

    private static string ModuleDisplayName(string group) => group switch
    {
        "face" => "面部",
        "body" => "身体",
        "arms" => "手臂",
        _ => group,
    };

    /// <summary>锁定开关变化：开 = 把该模块当前值全部钉进固定参数层；关 = 整组解除。
    /// （面部卡已拆成四个分组锁，走 <see cref="ApplyFaceGroupLock"/>；这里只处理 身体 / 手臂。）</summary>
    private void ApplyModuleOverrideState(string group, bool enabled)
    {
        var runtime = Runtime;
        if (runtime is null) return;
        if (!enabled)
        {
            runtime.ClearParameterOverrides(group);
            return;
        }

        foreach (var row in RowsFor(group))
        {
            runtime.SetParameterOverride(group, row.Id, (float)row.Value);
        }
    }

    /// <summary>保存当前值为一组预设（Data\live2d\parameter-presets.json，按模块分组）。</summary>
    public void SaveModulePreset(string group)
    {
        var rows = RowsFor(group).ToList();
        if (rows.Count == 0)
        {
            StatusText = "模型还没加载，没有可保存的参数";
            return;
        }

        var title = $"{ModuleDisplayName(group)}预设 {DateTime.Now:MM-dd HH:mm}";
        ParameterPresetStore.Save(Storage, group, title,
            rows.Select(r => (r.Id, (float)r.Value)).ToList());
        var message = $"已保存{ModuleDisplayName(group)}预设（{rows.Count} 个参数）——点「应用预设」随时固定还原到这组值";
        Log(message);
        StatusText = message;
    }

    /// <summary>应用已保存的预设：写回参数值并自动开启该模块的锁定（固定住不被动作 / 待机覆盖）。</summary>
    public void ApplyModulePreset(string group)
    {
        var preset = ParameterPresetStore.Load(Storage, group);
        if (preset is null || preset.Params.Count == 0)
        {
            StatusText = $"还没有保存过{ModuleDisplayName(group)}预设";
            return;
        }

        // 先开锁定（写值时自动进入固定参数层），再按预设写值；
        // 面部行写回各自的分组锁定层（faceHead / faceEye / faceMouth / faceTongue）
        SetGroupLock(group, true);
        var applied = 0;
        foreach (var row in RowsFor(group))
        {
            if (!preset.Params.TryGetValue(row.Id, out var value)) continue;
            row.SetValue(value);
            var runtimeGroup = group == "face" ? FaceRowRuntimeGroup((FaceParameterRowViewModel)row) : group;
            Runtime?.SetParameterOverride(runtimeGroup, row.Id, (float)row.Value);
            applied++;
        }

        var message = $"已应用{ModuleDisplayName(group)}预设并锁定（{applied} 个参数，保存于 {preset.SavedAt}）";
        Log(message);
        StatusText = message;
    }

    /// <summary>模型加载 / 重载完成后：按锁定状态把保存的预设重新钉回去（重启后也能还原）。
    /// 面部按 头部 / 眼睛 / 嘴 / 舌头 四个分组分别还原，预设文件仍共用 face 一份。</summary>
    private void RestoreModulePresetsAfterLoad()
    {
        foreach (var group in new[] { "faceHead", "faceEye", "faceMouth", "faceTongue", "body", "arms" })
        {
            if (!IsGroupLocked(group)) continue;
            var storeGroup = group.StartsWith("face", StringComparison.Ordinal) ? "face" : group;
            var preset = ParameterPresetStore.Load(Storage, storeGroup);
            if (preset is null) continue;

            foreach (var row in RowsFor(group))
            {
                if (!preset.Params.TryGetValue(row.Id, out var value)) continue;
                row.SetValue(value);
                Runtime?.SetParameterOverride(group, row.Id, (float)value);
            }
        }
    }

    /// <summary>
    /// 播放手势（「🖐 手臂 &amp; 姿势」卡的手势按钮）。
    /// 统一保持约 2.5 秒后自动播退出动作还原 —— 否则狗尾草 / 竖食指 / 抬手会一直定在半空。
    /// </summary>
    public void PlayGesture(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            ActionStatusText = "模型还没加载，无法播放手势";
            return;
        }

        try
        {
            Session.PlayGestureTemporarily(id.Trim(), 2.5);
            ActionStatusText = $"手势：{id.Trim()}（2.5 秒后自动还原）";
            StatusText = "手势：" + id.Trim();
            Log($"播放手势：{id.Trim()}（2.5 秒后自动还原）");
        }
        catch (Exception ex)
        {
            ActionStatusText = "手势播放失败：" + ex.Message;
        }
    }

    /// <summary>播放表演（多步小表演）。</summary>
    public void PlayPerformance(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            ActionStatusText = "模型还没加载，无法播放表演";
            return;
        }

        try
        {
            runtime.PlayPerformance(id.Trim());
            ActionStatusText = "表演：" + id.Trim();
            StatusText = "表演：" + id.Trim();
            Log("播放表演：" + id.Trim());
        }
        catch (Exception ex)
        {
            ActionStatusText = "表演播放失败：" + ex.Message;
        }
    }

    /// <summary>开始跳舞（模式 + 速度）。</summary>
    public void StartDance()
    {
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            ActionStatusText = "模型还没加载，无法跳舞";
            return;
        }

        var mode = SelectedDanceMode?.Value ?? DanceModeOptions[0].Value;
        try
        {
            runtime.StartDance(mode, DanceSpeed);
            IsDanceRunning = true;
            ActionStatusText = "跳舞中：" + mode + $"（速度 {DanceSpeed:0.00}x）";
            Log($"开始跳舞：{mode}，速度 {DanceSpeed:0.00}x");
        }
        catch (Exception ex)
        {
            ActionStatusText = "跳舞失败：" + ex.Message;
        }
    }

    /// <summary>停止所有演示（手势 / 表演 / 舞蹈 / 摇晃演示），把参数交还手动控制。</summary>
    public void StopAllDemos()
    {
        var runtime = Runtime;
        if (runtime is null) return;
        try
        {
            runtime.StopAllDemos();
            IsDanceRunning = false;
            ActionStatusText = "已停止所有演示：现在可以手动拖手臂参数了";
            StatusText = "已停止所有演示";
            Log("停止所有演示（手势 / 表演 / 舞蹈 / 摇晃）");
        }
        catch (Exception ex)
        {
            ActionStatusText = "停止演示失败：" + ex.Message;
        }
    }

    /// <summary>页面 100ms 定时器调用：刷新当前手势 / 表演 / 舞蹈状态。</summary>
    public void RefreshActionStatus()
    {
        var runtime = Runtime;
        if (runtime is null) return;

        try
        {
            var gesture = runtime.ActiveGesture ?? "";
            var performance = runtime.ActivePerformance ?? "";
            var dance = runtime.ActiveDance ?? "";

            var gestureText = string.IsNullOrWhiteSpace(gesture) ? "手势：—" : "手势：" + gesture;
            var performanceText = string.IsNullOrWhiteSpace(performance) ? "表演：—" : "表演：" + performance;
            var danceText = string.IsNullOrWhiteSpace(dance) ? "舞蹈：—" : "舞蹈：" + dance;
            var dancing = !string.IsNullOrWhiteSpace(dance);

            if (!string.Equals(ActiveGestureText, gestureText, StringComparison.Ordinal)) ActiveGestureText = gestureText;
            if (!string.Equals(ActivePerformanceText, performanceText, StringComparison.Ordinal)) ActivePerformanceText = performanceText;
            if (!string.Equals(ActiveDanceText, danceText, StringComparison.Ordinal)) ActiveDanceText = danceText;
            if (IsDanceRunning != dancing) IsDanceRunning = dancing;

            var status = dancing
                ? "正在跳舞：" + dance
                : !string.IsNullOrWhiteSpace(performance)
                    ? "正在表演：" + performance
                    : !string.IsNullOrWhiteSpace(gesture)
                        ? "正在做手势：" + gesture
                        : "动作：无（可点手势 / 表演 / 跳舞，或交给待机随机小动作）";
            if (!string.Equals(ActionStatusText, status, StringComparison.Ordinal)) ActionStatusText = status;
        }
        catch
        {
            // 动作系统正在热切换：忽略
        }
    }

    // ===================== 💬 说话 / 轻对话（Windows 自带 TTS） =====================

    /// <summary>可选语音（启动后从 <c>TtsService.GetVoices()</c> 读，失败显示错误不崩）。</summary>
    public ObservableCollection<OptionItem<string>> VoiceOptions { get; } = new();

    /// <summary>语音枚举失败信息（空 = 正常）。</summary>
    public string SpeechVoiceError
    {
        get => _speechVoiceError;
        private set
        {
            if (!Set(ref _speechVoiceError, value)) return;
            OnPropertyChanged(nameof(HasSpeechVoiceError));
        }
    }

    /// <summary>语音枚举有没有失败。</summary>
    public bool HasSpeechVoiceError => !string.IsNullOrWhiteSpace(SpeechVoiceError);

    /// <summary>当前选中语音（空 = 自动中文女声）。</summary>
    public OptionItem<string>? SelectedVoice
    {
        get => _selectedVoice;
        set
        {
            if (!Set(ref _selectedVoice, value)) return;
            Cfg.SpeechVoiceId = value?.Value ?? "";
            OnPropertyChanged();
            Session.ApplySpeechSettings();
            Log("语音：" + (value?.Label ?? "（自动中文女声）"));
        }
    }

    /// <summary>语速倍率（0.6 ~ 1.6）。</summary>
    public double SpeechRate
    {
        get => Math.Clamp(Cfg.SpeechRate, 0.6, 1.6);
        set
        {
            var clamped = Math.Clamp(value, 0.6, 1.6);
            if (Math.Abs(Cfg.SpeechRate - clamped) < 0.001) return;
            Cfg.SpeechRate = clamped;
            OnPropertyChanged();
            Session.ApplySpeechSettings();
        }
    }

    /// <summary>音调（-20 ~ 40，默认 12 = 软妹音）。</summary>
    public double SpeechPitchPercent
    {
        get => Math.Clamp(Cfg.SpeechPitchPercent, -20, 40);
        set
        {
            var clamped = Math.Clamp(value, -20, 40);
            if (Math.Abs(Cfg.SpeechPitchPercent - clamped) < 0.001) return;
            Cfg.SpeechPitchPercent = clamped;
            OnPropertyChanged();
            Session.ApplySpeechSettings();
        }
    }

    /// <summary>音量（0 ~ 1）。</summary>
    public double SpeechVolume
    {
        get => Math.Clamp(Cfg.SpeechVolume, 0, 1);
        set
        {
            var clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(Cfg.SpeechVolume - clamped) < 0.001) return;
            Cfg.SpeechVolume = clamped;
            OnPropertyChanged();
            Session.ApplySpeechSettings();
        }
    }

    /// <summary>
    /// 是否真的出声（默认开）。关闭后「说话」只显示聊天气泡：不合成、不联网、不动嘴型；
    /// 点桌宠摸头等互动仍会弹文字气泡。
    /// </summary>
    public bool SpeechEnabled
    {
        get => Cfg.SpeechEnabled;
        set
        {
            if (Cfg.SpeechEnabled == value) return;
            Cfg.SpeechEnabled = value;
            OnPropertyChanged();
            if (!value) Session.StopSpeaking();
            Session.ApplySpeechSettings();
            Log(value ? "语音朗读：开启" : "语音朗读：关闭（只显示气泡，不出声）");
        }
    }

    /// <summary>说话时是否显示聊天气泡（桌宠头顶）。</summary>
    public bool SpeechBubbleEnabled
    {
        get => Cfg.SpeechBubbleEnabled;
        set
        {
            if (Cfg.SpeechBubbleEnabled == value) return;
            Cfg.SpeechBubbleEnabled = value;
            OnPropertyChanged();
            Session.ApplySpeechSettings();
        }
    }

    /// <summary>说话时自动配一个小手势（更生动）。</summary>
    public bool SpeechAutoGesture
    {
        get => Cfg.SpeechAutoGesture;
        set
        {
            if (Cfg.SpeechAutoGesture == value) return;
            Cfg.SpeechAutoGesture = value;
            OnPropertyChanged();
            Session.ApplySpeechSettings();
        }
    }

    /// <summary>空闲随机自言自语（页面 / 桌宠可见且没在说话 / 放音乐时，60~120 秒说一句）。</summary>
    public bool SpeechIdleChatterEnabled
    {
        get => Cfg.SpeechIdleChatterEnabled;
        set
        {
            if (Cfg.SpeechIdleChatterEnabled == value) return;
            Cfg.SpeechIdleChatterEnabled = value;
            OnPropertyChanged();
            Session.ApplySpeechSettings();
            Log(value ? "空闲自言自语：开启" : "空闲自言自语：关闭");
        }
    }

    /// <summary>说话输入框。</summary>
    public string SpeechInput
    {
        get => _speechInput;
        set => Set(ref _speechInput, value);
    }

    /// <summary>当前是否在说话。</summary>
    public bool IsSpeaking
    {
        get => _isSpeaking;
        private set => Set(ref _isSpeaking, value);
    }

    /// <summary>说话时的嘴型开合（0~1，实时）。</summary>
    public double SpeechMouthOpen
    {
        get => _speechMouthOpen;
        private set => Set(ref _speechMouthOpen, value);
    }

    /// <summary>语音状态行。</summary>
    public string SpeechStatusText
    {
        get => _speechStatusText;
        private set => Set(ref _speechStatusText, value);
    }

    /// <summary>聊天记录（最近 20 条，最新在最上面）。</summary>
    public ObservableCollection<ChatMessageViewModel> ChatMessages { get; } = new();

    /// <summary>一句话总开关状态文本（给卡片角标用）。</summary>
    public string SpeechSummaryText => "微软 Edge 在线软妹音 · 断网自动回退本地";
}
