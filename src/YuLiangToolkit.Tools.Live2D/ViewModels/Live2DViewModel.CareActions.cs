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
    // ---------- 买 / 扔 / 打开聊天窗 ----------

    /// <summary>买一个饭团（参数：<see cref="RiceBallKind"/> 枚举 / int 下标都行）。</summary>
    public RelayCommand BuyRiceBallCommand { get; }

    /// <summary>把一个饭团丢到屏幕上（参数：<see cref="RiceBallKind"/> 枚举 / int 下标都行）。</summary>
    public RelayCommand SpawnRiceBallCommand { get; }

    /// <summary>打开 / 关闭 AI 聊天窗（聊天窗里也能投喂、看每日任务）。</summary>
    public RelayCommand OpenCareChatCommand { get; }

    /// <summary>命令参数转饭团种类（枚举 / 数字下标 / 名字三种都收，认不出按三角形）。</summary>
    private static RiceBallKind ToRiceBallKind(object? parameter)
    {
        switch (parameter)
        {
            case RiceBallKind kind:
                return kind;
            case int index:
                return (RiceBallKind)Math.Clamp(index, 0, RiceBallCatalog.Count - 1);
            case string text when Enum.TryParse<RiceBallKind>(text, out var parsed):
                return parsed;
            default:
                return RiceBallKind.Triangle;
        }
    }

    private void BuyRiceBall(RiceBallKind kind)
    {
        var food = RiceBallCatalog.Get(kind);
        var noticeRevision = _careNoticeRevision;
        try
        {
            if (Session.BuyRiceBall(kind))
            {
                CareActionText = $"买了一个{food.Name}（-{food.Price} 金币），库存 +1";
                Log("养成：" + CareActionText);
            }
            else if (_careNoticeRevision == noticeRevision)
            {
                // 服务没给更具体的原因（提示事件已经写进 CareActionText 的情况不覆盖）
                CareActionText = "买不了：" + DescribeCareFailure(food);
                Log("养成：" + CareActionText);
            }
        }
        catch (Exception ex)
        {
            CareActionText = "买饭团失败：" + ex.Message;
            Log("养成：" + CareActionText);
        }
    }

    private void SpawnRiceBall(RiceBallKind kind)
    {
        var food = RiceBallCatalog.Get(kind);
        var noticeRevision = _careNoticeRevision;
        try
        {
            if (Session.SpawnRiceBall(kind))
            {
                CareActionText = $"把{food.Name}丢到了屏幕上，拖住甩给大肥鱼吧";
                Log("把饭团丢到了屏幕上，拖住甩给大肥鱼吧");
            }
            else if (_careNoticeRevision == noticeRevision)
            {
                CareActionText = "扔不出去：" + DescribeCareFailure(food);
                Log("养成：" + CareActionText);
            }
        }
        catch (Exception ex)
        {
            CareActionText = "扔饭团失败：" + ex.Message;
            Log("养成：" + CareActionText);
        }
    }

    /// <summary>
    /// 买 / 扔失败时按当前状态猜一句中文原因兜底（会话 API 只回 bool，
    /// 服务自己发的提示会先写进 <see cref="CareActionText"/>，那种情况不会走到这里）。
    /// </summary>
    private string DescribeCareFailure(RiceBallFood food)
    {
        if (!Cfg.PetCareEnabled) return "养成系统总开关关着，先在左侧打开总开关。";
        if (Cfg.PetCoinsLocked) return "金币已锁定，买不了、也扔不出去（先取消「锁定金币」）。";

        try
        {
            var care = Session.Care;
            if (care.GetInventory(food.Kind) <= 0)
            {
                var missing = food.Price - care.Coins;
                return missing > 0
                    ? $"没有{food.Name}库存，金币也还差 {missing} 枚。"
                    : $"没有{food.Name}库存，先买一个。";
            }
        }
        catch
        {
            // 服务未就绪：用下面的兜底文案
        }

        return "桌宠还没显示 / 养成服务未就绪，稍后再试。";
    }

    /// <summary>一句话库存 / 任务里的饭团简称（目录里的名字是「三角形饭团 / …」，省掉「饭团」两个字）。</summary>
    private static string CareFoodShortName(RiceBallFood food)
        => food.Name.EndsWith("饭团", StringComparison.Ordinal) ? food.Name[..^2] : food.Name;

    private int GetCareInventorySafe(RiceBallKind kind)
    {
        // 页面首次创建 ViewModel 时 Session.ViewModel 还没指过来，这一刻访问懒创建的 Session.Care
        // 会再触发一次 EnsureViewModel → 递归创建模型，所以先返回 0，等页面 Loaded 后 ReloadCare 再刷。
        if (Session.ViewModel is null) return 0;
        try { return Session.Care.GetInventory(kind); }
        catch { return 0; }
    }

    private int GetCareProgressSafe(DailyTaskKind kind)
    {
        if (Session.ViewModel is null) return 0;
        try { return Session.Care.GetTaskProgress(kind); }
        catch { return 0; }
    }

    private bool IsCareTaskRewardedSafe(DailyTaskKind kind)
    {
        if (Session.ViewModel is null) return false;
        try { return Session.Care.IsTaskRewarded(kind); }
        catch { return false; }
    }

    // ===================== 截图 / 日志 =====================

    /// <summary>最近一次截图结果文本。</summary>
    public string LastScreenshotText
    {
        get => _lastScreenshotText;
        private set => Set(ref _lastScreenshotText, value);
    }

    // ===================== 命令 =====================

    public RelayCommand ReloadModelCommand { get; }
    public RelayCommand ChooseModelFolderCommand { get; }
    public RelayCommand UseBuiltInModelCommand { get; }
    public RelayCommand OpenModelFolderCommand { get; }
    public RelayCommand ResetParametersCommand { get; }
    public RelayCommand ResetPartsCommand { get; }
    public RelayCommand PlayMotionCommand { get; }
    public RelayCommand StopMotionCommand { get; }
    public RelayCommand ToggleExpressionCommand { get; }
    public RelayCommand ClearExpressionsCommand { get; }

    /// <summary>套用组合预设（参数 = <see cref="ExpressionPresetItem"/>；先清空再逐个叠加）。</summary>
    public RelayCommand ApplyExpressionPresetCommand { get; }
    public RelayCommand TogglePetCommand { get; }
    public RelayCommand CenterPetCommand { get; }
    public RelayCommand ResetPetPositionCommand { get; }
    public RelayCommand TakeScreenshotCommand { get; }
    public RelayCommand OpenScreenshotFolderCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand ClearSelectedDrawableCommand { get; }
    public AsyncRelayCommand RefreshCamerasCommand { get; }
    public RelayCommand ResetMocapCalibrationCommand { get; }
    public RelayCommand CalibrateMocapNeutralCommand { get; }
    public RelayCommand ShakeSwayCommand { get; }
    public RelayCommand StopSwayCommand { get; }
    public RelayCommand ApplyFacePresetCommand { get; }
    public RelayCommand SaveFacePresetCommand { get; }
    public RelayCommand ApplyFaceSavedPresetCommand { get; }
    public RelayCommand SaveBodyPresetCommand { get; }
    public RelayCommand ApplyBodySavedPresetCommand { get; }
    public RelayCommand SaveArmPresetCommand { get; }
    public RelayCommand ApplyArmSavedPresetCommand { get; }

    // ===== 手臂 & 姿势 / 动作演示 =====
    public RelayCommand PlayGestureCommand { get; }
    public RelayCommand PlayPerformanceCommand { get; }
    public RelayCommand StartDanceCommand { get; }
    public RelayCommand StopDanceCommand { get; }
    public RelayCommand StopAllDemosCommand { get; }
    public RelayCommand RandomActionCommand { get; }

    // ===== 说话 / 轻对话 =====
    public RelayCommand TryVoiceCommand { get; }
    public RelayCommand SpeakCommand { get; }
    public RelayCommand StopSpeakingCommand { get; }
    public RelayCommand RandomSayCommand { get; }
    public RelayCommand SpeakPresetCommand { get; }
    public RelayCommand SendChatCommand { get; }
    public RelayCommand ClearChatCommand { get; }

    // ===== 🤖 AI 聊天 · 好感度（DeepSeek） =====
    /// <summary>打开 / 关闭 AI 聊天窗。</summary>
    public RelayCommand OpenAiChatWindowCommand { get; }
    /// <summary>测试 DeepSeek 连接。</summary>
    public AsyncRelayCommand TestAiConnectionCommand { get; }
    /// <summary>清空 AI 聊天记录（好感度不动）。</summary>
    public RelayCommand ClearAiConversationCommand { get; }
    /// <summary>好感度重置为 50。</summary>
    public RelayCommand ResetAiAffectionCommand { get; }
    /// <summary>清除已保存的 API Key。</summary>
    public RelayCommand ClearAiApiKeyCommand { get; }

    // ===================== 加载状态回调（由 Live2DSession 调用） =====================

    /// <summary>会话开始加载模型。</summary>
    public void SetLoadStarted()
    {
        IsLoading = true;
        IsLoaded = false;
        LoadErrorText = "";
        LoadProgress = 0;
        LoadProgressText = "0%";
        ModelName = "（加载中…）";
        StatusText = "正在加载模型…";
        RaiseAll();
    }

    /// <summary>加载进度变化（会话在 UI 线程调用）。</summary>
    public void SetLoadProgress(double progress)
    {
        LoadProgress = progress;
        LoadProgressText = $"{progress * 100:0}%";
        OnPropertyChanged(nameof(ModelStatusText));
    }

    /// <summary>加载失败（会话在 UI 线程调用）。</summary>
    public void SetLoadFailed(string error)
    {
        IsLoading = false;
        IsLoaded = false;
        LoadErrorText = error;
        ModelName = "（加载失败）";
        StatusText = "模型加载失败：" + error;
        RaiseAll();
    }

    /// <summary>
    /// 接上 / 摘掉模型运行时（会话在 UI 线程调用；null = 释放后清空界面状态）。
    /// 这里一次性把信息卡 / 参数 / 部件 / 动作 / 表情全部重建。
    /// </summary>
    public void AttachRuntime(ModelRuntime? runtime, double loadMilliseconds)
    {
        if (runtime is null)
        {
            IsLoaded = false;
            IsLoading = false;
            ModelName = "（未加载）";
            InfoRows.Clear();
            ParameterGroups.Clear();
            PartGroups.Clear();
            Motions.Clear();
            Expressions.Clear();
            ExpressionGroupRows.Clear();
            DecorationRows.Clear();
            IdleMotionOptions.Clear();
            SelectedIdleMotion = null;
            SelectedDrawableIndex = -1;
            SelectedDrawableText = "（点击预览里的模型可命中网格 / 部件名）";
            ParameterTotalText = "0 个参数";
            PartTotalText = "0 个部件";
            MotionSummaryText = "0 个动作";
            ExpressionSummaryText = "0 个表情 · 已激活 0 个";
            CurrentMotionName = "（无）";
            IsMotionPlaying = false;
            MotionProgress = 0;
            MotionTimeText = "0.0 / 0.0 s";
            PreviewStatsText = "—";
            ClearFaceParameters();
            ClearArmParameters();
            ClearBodyTestParameters();
            RaiseAll();
            return;
        }

        IsLoading = false;
        IsLoaded = runtime.IsLoaded;
        LoadProgress = 1;
        LoadProgressText = "100%";
        LoadErrorText = "";
        ModelName = string.IsNullOrWhiteSpace(runtime.ModelName) ? "（未命名模型）" : runtime.ModelName;
        CurrentModelSourceText = string.IsNullOrWhiteSpace(Cfg.ModelFolder)
            ? "内置模型（DeepSeek 大肥鱼）"
            : "自定义模型：" + Cfg.ModelFolder;

        BuildModelInfo(runtime, loadMilliseconds);
        BuildParameterGroups();
        BuildPartGroups();
        BuildMotionRows(runtime);
        BuildExpressionRows(runtime);
        BuildIdleMotionOptions(runtime);
        BuildFaceParameters(runtime);
        BuildArmParameters(runtime);
        BuildBodyTestParameters(runtime);
        RestoreModulePresetsAfterLoad();
        RefreshFrameState(runtime);
        RaiseAll();
    }

    // ===================== 帧状态刷新（由会话 / 页面调用） =====================

    /// <summary>每帧（节流后）刷新动作进度 / 表情状态等界面状态。</summary>
    public void RefreshFrameState(ModelRuntime runtime)
    {
        try
        {
            var current = runtime.CurrentMotion;
            IsMotionPlaying = current is not null;
            CurrentMotionName = current?.Name ?? "（无）";
            var time = runtime.CurrentMotionTime;
            var total = current?.Duration ?? 0;
            MotionProgress = total > 0 ? time / total : 0;
            MotionTimeText = current is null ? "0.0 / 0.0 s" : $"{time:0.0} / {total:0.0} s";

            foreach (var row in Motions)
            {
                var isCurrent = current is not null
                                && (ReferenceEquals(row.Motion, current)
                                    || string.Equals(row.Motion.Name, current.Name, StringComparison.Ordinal));
                row.IsCurrent = isCurrent;
                if (!isCurrent) continue;
                row.Progress = MotionProgress;
                row.TimeText = MotionTimeText;
            }

            // 表情是多选叠加的：每帧把每一行的高亮对到运行时的真实状态。
            // 这样桌宠双击随机表情、AI 联动表情、某个表情淡出结束之后，工具页都会自己跟上。
            RefreshExpressionStates(runtime);
        }
        catch
        {
            // 运行时还没准备好：忽略这一帧
        }
    }

    /// <summary>预览区每半秒更新一次的统计文本（FPS / 网格 / 三角形 / 耗时）。</summary>
    public void UpdatePreviewStats(double fps, RenderStats stats, double tickMilliseconds)
    {
        if (!Cfg.ShowPreviewStats)
        {
            PreviewStatsText = "";
            return;
        }

        PreviewStatsText =
            $"FPS {fps:0} · 网格 {stats.DrawablesDrawn} · 三角形 {stats.TrianglesDrawn:N0} · " +
            $"Tick {tickMilliseconds:0.0} ms · 渲染 {stats.RenderMilliseconds:0.0} ms · 蒙版 {stats.MaskPasses}";
    }

    /// <summary>预览点击命中一个网格（-1 / 空 = 清空选中）。</summary>
    public void SetPickedDrawable(int drawableIndex, string drawableId, string detailText)
    {
        SelectedDrawableIndex = drawableIndex;
        SelectedDrawableText = drawableIndex < 0
            ? "（点击预览里的模型可命中网格 / 部件名）"
            : $"网格 #{drawableIndex}「{drawableId}」{(string.IsNullOrWhiteSpace(detailText) ? "" : " · " + detailText)}";
        if (drawableIndex >= 0) Log("[命中] " + SelectedDrawableText);
    }

    /// <summary>鼠标在预览里移动时更新左下角的眼控目标文本（由页面代码后置调用）。</summary>
    public void SetEyeTargetDisplay(float canvasX, float canvasY)
        => EyeTargetText = $"眼控：({canvasX:0}, {canvasY:0}) px";

    /// <summary>鼠标离开预览：眼控目标清空。</summary>
    public void ClearEyeTargetDisplay() => EyeTargetText = "眼控：—";

    // ===================== 建模数据（加载完成时一次） =====================

    private void BuildModelInfo(ModelRuntime runtime, double loadMilliseconds)
    {
        InfoRows.Clear();
        try
        {
            var model = runtime.Model;
            var asset = runtime.Asset;
            var visibleCount = 0;
            foreach (var drawable in model.Drawables)
            {
                if (drawable.IsVisible) visibleCount++;
            }

            void Add(string name, string value) => InfoRows.Add(new ModelInfoRow(name, value));

            Add("模型名称", ModelName);
            try { Add("moc 格式", $"{CubismMoc.DescribeMocVersion(model.MocVersion)}（v{model.MocVersion}）"); }
            catch { Add("moc 格式", "读取失败"); }
            try { Add("Core 版本", CubismMoc.GetCoreVersionText()); }
            catch { Add("Core 版本", "未知"); }
            Add("画布", $"{model.CanvasWidthPixels:0} × {model.CanvasHeightPixels:0} px（ppu {model.PixelsPerUnit:0}）");
            Add("参数 / 部件", $"{model.ParameterCount} / {model.PartCount}");
            Add("网格", $"{model.DrawableCount}（当前可见 {visibleCount}）");
            Add("顶点 / 三角形", $"{model.TotalVertexCount:N0} / {model.TotalTriangleCount:N0}");
            Add("纹理", $"{asset?.TexturePaths.Count ?? model.TexturesUsed} 张（限 {TextureMaxSize}）");
            Add("动作 / 表情", $"{runtime.Motions.Count} / {runtime.Expressions.Count}");
            Add("物理", string.IsNullOrWhiteSpace(asset?.PhysicsPath) ? "无" : Path.GetFileName(asset!.PhysicsPath));
            Add("纹理尺寸上限", TextureMaxSize + " px");
            Add("加载耗时", $"{loadMilliseconds:0} ms");
            Add("模型目录", asset?.Directory ?? "（未知）");
        }
        catch (Exception ex)
        {
            InfoRows.Add(new ModelInfoRow("信息读取", "失败：" + ex.Message));
        }
    }

    private void BuildParameterGroups()
    {
        ParameterGroups.Clear();
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            ParameterTotalText = "0 个参数";
            return;
        }

        List<ParameterBinding> bindings;
        try { bindings = runtime.Parameters.ToList(); }
        catch { return; }

        var filter = ParameterSearchText.Trim();
        var matched = filter.Length == 0
            ? bindings
            : bindings.Where(binding => Matches(binding.DisplayName, filter) || Matches(binding.Id, filter)).ToList();

        // cdi3 分组的顺序 = 参数第一次出现的顺序（分组名由模型运行时从 cdi3 填好）
        var groups = matched
            .GroupBy(binding => string.IsNullOrWhiteSpace(binding.GroupName) ? "其他" : binding.GroupName)
            .ToList();
        var searching = filter.Length > 0;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = new ParameterGroupViewModel(groups[i].Key, groups[i].ToList());
            if (searching || i == 0) group.IsExpanded = true;
            ParameterGroups.Add(group);
        }

        ParameterTotalText = filter.Length == 0
            ? $"{bindings.Count} 个参数 · {groups.Count} 组"
            : $"搜到 {matched.Count} 个 / 共 {bindings.Count} 个参数";
    }

    private static bool Matches(string? text, string filter)
        => !string.IsNullOrEmpty(text)
           && text.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private void BuildPartGroups()
    {
        PartGroups.Clear();
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            PartTotalText = "0 个部件";
            return;
        }

        List<PartBinding> bindings;
        try { bindings = runtime.Parts.ToList(); }
        catch { return; }

        var groups = bindings
            .GroupBy(binding => string.IsNullOrWhiteSpace(binding.GroupName) ? "其他" : binding.GroupName)
            .ToList();
        for (var i = 0; i < groups.Count; i++)
        {
            var group = new PartGroupViewModel(groups[i].Key, groups[i].ToList());
            if (i == 0) group.IsExpanded = true;
            PartGroups.Add(group);
        }

        PartTotalText = $"{bindings.Count} 个部件 · {groups.Count} 组";
    }

    private void BuildMotionRows(ModelRuntime runtime)
    {
        Motions.Clear();
        try
        {
            foreach (var motion in runtime.Motions)
            {
                // 默认「单次播放」（播完自动回 IDLE 待机）；要循环就勾行尾的循环框
                Motions.Add(new MotionRowViewModel(motion, Cfg.MotionLoopDefault));
            }
        }
        catch { /* 运行时还在准备中 */ }
        MotionSummaryText = $"{Motions.Count} 个动作";
    }

    /// <summary>
    /// 「装饰」类表情名单（用户要求把偏装饰的东西单独分组，别和五官表情混在一起）：
    /// 兔牙、黑框眼镜、单片眼镜、裙子切换、胸口衣服、脱鞋、尾巴开关、钢盆、加载、体型1、体型2、默认体型。
    /// <para>不在名单里的都归到「表情 / 姿势」分组 —— 以后模型加了新表情，默认还在这边，不会突然找不到。</para>
    /// </summary>
    private static readonly HashSet<string> DecorationExpressionNames = new(StringComparer.Ordinal)
    {
        "兔牙",
        "黑框眼镜",
        "单片眼镜",
        "裙子切换",
        "胸口衣服",
        "脱鞋",
        "尾巴开关",
        "钢盆",
        "加载",
        "体型1",
        "体型2",
        "默认体型",
    };

    /// <summary>这个名字是不是「装饰」类（见 <see cref="DecorationExpressionNames"/>）。</summary>
    private static bool IsDecorationExpression(string? name)
        => !string.IsNullOrWhiteSpace(name) && DecorationExpressionNames.Contains(name.Trim());

    private void BuildExpressionRows(ModelRuntime runtime)
    {
        Expressions.Clear();
        ExpressionGroupRows.Clear();
        DecorationRows.Clear();
        try
        {
            foreach (var expression in runtime.Expressions)
            {
                var row = new ExpressionRowViewModel(expression);

                // 同一批行对象分别塞进两个分组集合：行上的 IsApplied 是共享的，
                // 所以不管从哪个分组点，两边的勾选状态都一致。
                Expressions.Add(row);
                if (IsDecorationExpression(expression.Name))
                {
                    DecorationRows.Add(row);
                }
                else
                {
                    ExpressionGroupRows.Add(row);
                }
            }
        }
        catch { /* 运行时还在准备中 */ }

        // 加载完就按运行时真实状态刷一遍高亮（重新加载模型时可能已经有表情在生效）
        RefreshExpressionStates(runtime);
        Log($"表情分组：表情 / 姿势 {ExpressionGroupRows.Count} 个，装饰 {DecorationRows.Count} 个");
    }

    private void BuildIdleMotionOptions(ModelRuntime runtime)
    {
        IdleMotionOptions.Clear();
        IdleMotionOptions.Add(new OptionItem<string>("", "自动（按动作文件建议）"));
        try
        {
            foreach (var motion in runtime.Motions)
            {
                IdleMotionOptions.Add(new OptionItem<string>(
                    motion.Name,
                    motion.IsIdleCandidate ? motion.Name + "（推荐）" : motion.Name));
            }
        }
        catch { /* 运行时还在准备中 */ }

        var wanted = Cfg.IdleMotion?.Trim() ?? "";
        _selectedIdleMotion = IdleMotionOptions.FirstOrDefault(option =>
                              string.Equals(option.Value, wanted, StringComparison.OrdinalIgnoreCase))
                          ?? IdleMotionOptions.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedIdleMotion));
    }

    // ===================== 参数 / 部件操作 =====================

    private void ResetAllParameters()
    {
        Session.ResetAll();
        foreach (var group in ParameterGroups) group.InvalidateRows();
        foreach (var group in PartGroups) group.InvalidateRows();

        // 重置会把所有表情清掉：按运行时真实状态刷新每一行的高亮
        RefreshExpressionStates();
        foreach (var row in Motions)
        {
            row.IsCurrent = false;
            row.Progress = 0;
            row.TimeText = "";
        }
        StatusText = "已重置全部参数与部件";
    }

    private void ResetAllParts()
    {
        try
        {
            Runtime?.Model.ResetPartOpacities();
            foreach (var group in PartGroups) group.InvalidateRows();
            Log("部件不透明度已全部恢复显示");
            StatusText = "部件已全部显示";
        }
        catch (Exception ex)
        {
            Log("重置部件失败：" + ex.Message);
        }
    }

    // ===================== 动作 / 表情操作 =====================

    private void PlayMotion(MotionRowViewModel? row)
    {
        if (row is null) return;
        Session.PlayMotion(row.Motion, row.Loop, MotionFadeSeconds);
        StatusText = "正在播放动作：" + row.Name;
    }

    private void StopMotion()
    {
        Session.StopMotion();
        StatusText = "已停止动作";
    }

    /// <summary>
    /// 表情卡点击（多选开关）：没激活 → 淡入叠加这一个（不碰其它表情）；已激活 → 只取消这一个，
    /// 其它叠加中的表情继续。全部清除用「全部清除」按钮（<see cref="ClearExpressionsCommand"/>）。
    /// </summary>
    private void ToggleExpression(ExpressionRowViewModel? row)
    {
        if (row is null) return;
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        // 「竖食指开 / 关」以前是直接改参数，手势会一直卡在竖起状态；
        // 改成走手势播放 / 停止（作者原生 enter/exit 动画），点开自动播、到点 / 再点会播退出动作还原。
        if (string.Equals(row.Name, "竖食指开", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(row.Name, "竖食指关", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (string.Equals(row.Name, "竖食指开", StringComparison.OrdinalIgnoreCase))
                {
                    Session.PlayGestureTemporarily("竖起食指", 3.0);
                    Log("手势：竖起食指（3 秒后自动还原）");
                    StatusText = "竖起食指…";
                }
                else
                {
                    Session.StopGesture();
                    Log("手势：竖起食指 → 还原");
                    StatusText = "收起手指";
                }
                RefreshExpressionStates(runtime);
            }
            catch (Exception ex)
            {
                Log("切换竖食指失败：" + ex.Message);
            }
            return;
        }

        try
        {
            var fade = Math.Clamp(Cfg.ExpressionFadeSeconds, 0, 2);
            if (runtime.IsExpressionActive(row.Expression))
            {
                // 只淡出这一个（其它已叠加的表情不动）
                Session.RemoveExpression(row.Expression, fade);
                Log($"取消表情：{row.Name}");
                StatusText = $"已取消：{row.Name}";
            }
            else
            {
                // 叠加上去：不再清掉旧表情 —— 点新的不会让旧的淡出
                Session.ApplyExpression(row.Expression, fade);
                Log($"叠加表情：{row.Name}");
                StatusText = $"已叠加：{row.Name}";
            }

            RefreshExpressionStates(runtime);
        }
        catch (Exception ex)
        {
            Log("切换表情失败：" + ex.Message);
        }
    }

    /// <summary>表情区「举手 / 竖食指 / 狗尾草」按钮：点一下播放，再点 / 3 秒后自动还原。</summary>
    private void ToggleGestureChip(ActionChipViewModel? chip)
    {
        if (chip is null) return;
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded) return;
        try
        {
            if (string.Equals(runtime.ActiveGesture, chip.Id, StringComparison.Ordinal))
            {
                Session.StopGesture();
                Log($"手势还原：{chip.Label}");
                StatusText = $"已还原：{chip.Label}";
            }
            else
            {
                Session.PlayGestureTemporarily(chip.Id, 3.0);
                Log($"手势：{chip.Label}（3 秒后自动还原）");
                StatusText = chip.Label;
            }
        }
        catch (Exception ex)
        {
            Log("手势切换失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 切换成「只激活这一个表情」（桌宠双击随机表情仍走这里）：先全部清除，再施加这一个。
    /// <paramref name="holdSeconds"/> 大于 0 时自动还原（双击彩蛋传 4 秒），避免随机到「前倾」后一直不回正。
    /// <para>表情卡本身已改成多选叠加；这个方法是给「只想留一个」的调用方用的，不再维护单选高亮字段，
    /// 高亮由 <see cref="RefreshExpressionStates"/> 从运行时真实状态现算。</para>
    /// </summary>
    public void ActivateSingleExpression(ExpressionEntry expression, double fadeSeconds, double holdSeconds = 0)
    {
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        try
        {
            var fade = Math.Clamp(fadeSeconds, 0, 2);
            Session.ClearExpressions(fade);
            if (holdSeconds > 0) Session.ApplyExpressionTemporarily(expression, holdSeconds, fade);
            else Session.ApplyExpression(expression, fade);
            RefreshExpressionStates(runtime);
            Log($"切换表情：{expression.Name}" + (holdSeconds > 0 ? $"（{holdSeconds:0.#} 秒后自动还原）" : ""));
            StatusText = $"当前表情：{expression.Name}";
        }
        catch (Exception ex)
        {
            Log("切换表情失败：" + ex.Message);
        }
    }

    private void ClearAllExpressions()
    {
        var fade = Math.Clamp(Cfg.ExpressionFadeSeconds, 0, 2);
        Session.ClearExpressions(fade);
        RefreshExpressionStates();
        Log("已清除全部表情（回到默认表情）");
        StatusText = "已清除全部表情";
    }

    /// <summary>
    /// 把每一行的高亮对到运行时的真实状态（<c>runtime.IsExpressionActive(该行表情)</c>）：
    /// 多选叠加下「哪些表情正生效」只有运行时知道，界面不再自己记一份，
    /// 所以桌宠双击 / AI 联动 / 淡出结束之后高亮都能自己跟上。
    /// </summary>
    private void RefreshExpressionStates(ModelRuntime? runtime = null)
    {
        runtime ??= Runtime;
        if (runtime is null || !runtime.IsLoaded)
        {
            foreach (var row in Expressions) row.IsApplied = false;
            UpdateExpressionSummary();
            return;
        }

        var active = 0;
        foreach (var row in Expressions)
        {
            var isActive = runtime.IsExpressionActive(row.Expression);
            row.IsApplied = isActive;
            if (isActive) active++;
        }

        ExpressionSummaryText = $"{Expressions.Count} 个表情 · 已激活 {active} 个";
    }

    /// <summary>按行上的 IsApplied 现数一遍，更新「N 个表情 · 已激活 M 个」。</summary>
    private void UpdateExpressionSummary()
    {
        var active = 0;
        foreach (var row in Expressions)
        {
            if (row.IsApplied) active++;
        }

        ExpressionSummaryText = $"{Expressions.Count} 个表情 · 已激活 {active} 个";
    }

    // ===================== 组合预设（一键套用） =====================

    /// <summary>组合预设名单（只在这里维护；界面自动按集合生成按钮）。</summary>
    private void BuildExpressionPresets()
    {
        ExpressionPresets.Clear();
        AddPreset("害羞心动", new[] { "爱心眼", "脸红", "前倾" });
        AddPreset("委屈", new[] { "流泪", "＞＜" });
        AddPreset("生气", new[] { "黑脸", "流冷汗" });
        AddPreset("屑屑", new[] { "屑屑眼" });
        AddPreset("撒娇", new[] { "爱心眼", "脸红" });
        AddPreset("小恶魔", new[] { "黑脸", "爱心眼" });

        void AddPreset(string name, string[] expressionNames)
            => ExpressionPresets.Add(new ExpressionPresetItem(name, expressionNames));
    }

    /// <summary>
    /// 套用组合预设：先全部清除，再按名字从 <c>runtime.Expressions</c> 里找出来逐个叠加。
    /// 找不到的表情跳过（换模型后名字对不上也不报错），最后在日志里说清楚套了哪些 / 少了哪些。
    /// </summary>
    private void ApplyExpressionPreset(ExpressionPresetItem? preset)
    {
        if (preset is null) return;
        var runtime = Runtime;
        if (runtime is null || !runtime.IsLoaded) return;

        try
        {
            var fade = Math.Clamp(Cfg.ExpressionFadeSeconds, 0, 2);
            Session.ClearExpressions(fade);

            var applied = new List<string>(preset.ExpressionNames.Count);
            var missing = new List<string>(preset.ExpressionNames.Count);
            foreach (var name in preset.ExpressionNames)
            {
                var expression = FindExpressionByName(runtime, name);
                if (expression is null)
                {
                    missing.Add(name);
                    continue;
                }

                Session.ApplyExpression(expression, fade);
                applied.Add(expression.Name);
            }

            RefreshExpressionStates(runtime);
            Log(applied.Count == 0
                ? $"预设「{preset.Name}」没套上（模型里找不到：{string.Join(" / ", missing)}）"
                : missing.Count == 0
                    ? $"套用预设「{preset.Name}」：{string.Join(" + ", applied)}"
                    : $"套用预设「{preset.Name}」：{string.Join(" + ", applied)}（缺少 {string.Join(" / ", missing)}）");
            StatusText = applied.Count == 0
                ? $"预设「{preset.Name}」里没有这个模型的表情"
                : $"已套用预设：{preset.Name}";
        }
        catch (Exception ex)
        {
            Log("套用预设失败：" + ex.Message);
        }
    }

    /// <summary>按名字在模型的表情列表里找（先精确匹配、再忽略大小写；找不到返回 null）。</summary>
    private static ExpressionEntry? FindExpressionByName(ModelRuntime runtime, string name)
    {
        var wanted = name?.Trim() ?? "";
        if (wanted.Length == 0) return null;

        foreach (var expression in runtime.Expressions)
        {
            if (string.Equals(expression.Name, wanted, StringComparison.Ordinal)) return expression;
        }

        foreach (var expression in runtime.Expressions)
        {
            if (string.Equals(expression.Name, wanted, StringComparison.OrdinalIgnoreCase)) return expression;
        }

        return null;
    }

    // ===================== 模型文件夹 =====================

    private void ChooseModelFolder()
    {
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = "选择 Live2D 模型文件夹（里面有 .model3.json / .moc3）",
                Multiselect = false,
            };
            var current = Cfg.ModelFolder;
            if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            {
                dialog.InitialDirectory = current;
            }
            if (dialog.ShowDialog() != true) return;

            Cfg.ModelFolder = dialog.FolderName;
            OnPropertyChanged(nameof(CurrentModelSourceText));
            Log("已选择模型文件夹：" + dialog.FolderName);
            StatusText = "正在加载新模型…";
            Session.ReloadModel();
        }
        catch (Exception ex)
        {
            Log("选择模型文件夹失败：" + ex.Message);
        }
    }

    private void UseBuiltInModel()
    {
        Cfg.ModelFolder = "";
        OnPropertyChanged(nameof(CurrentModelSourceText));
        Log("已切回内置模型（DeepSeek 大肥鱼）");
        StatusText = "正在加载内置模型…";
        Session.ReloadModel();
    }

    private void OpenModelFolder()
    {
        try
        {
            var folder = string.IsNullOrWhiteSpace(Cfg.ModelFolder)
                ? Live2DModelAsset.BuiltInModelDirectory
                : Cfg.ModelFolder;
            if (!Directory.Exists(folder))
            {
                Log("模型文件夹不存在：" + folder);
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("打开模型文件夹失败：" + ex.Message);
        }
    }

    // ===================== 截图 / 日志 =====================

    private void TakeScreenshot()
    {
        try
        {
            var bitmap = Session.Runtime?.Renderer?.CaptureBitmap();
            if (bitmap is null)
            {
                Log("还没有渲染出画面，无法截图（等模型加载完再试）");
                StatusText = "截图失败：还没有画面";
                return;
            }

            var fileName = $"live2d-{DateTime.Now:yyyyMMdd-HHmmss}.png";
            var relative = Path.Combine("screenshots", fileName);
            using var stream = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            var path = Storage.WriteBytes(relative, stream.ToArray());
            if (string.IsNullOrWhiteSpace(path))
            {
                Log("截图保存失败（Data 目录不可写？）");
                StatusText = "截图保存失败";
                return;
            }

            LastScreenshotText = path;
            Log("截图已保存：" + path);
            StatusText = "截图已保存：" + path;
            OpenScreenshotFolderCommand.Execute(null);
        }
        catch (Exception ex)
        {
            Log("截图失败：" + ex.Message);
            StatusText = "截图失败：" + ex.Message;
        }
    }

    private void OpenScreenshotFolder()
    {
        try
        {
            var folder = Path.GetDirectoryName(Storage.PathOf(Path.Combine("screenshots", "live2d.png")));
            if (string.IsNullOrEmpty(folder)) return;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("打开截图文件夹失败：" + ex.Message);
        }
    }

    // ===================== 配置 / 会话事件 =====================

    private void OnConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 配置文件被「重建配置」原地改回默认值时会发一次空属性名：把界面和运行时设置都重新套一遍
        if (!string.IsNullOrEmpty(e.PropertyName)) return;
        _selectedSwayMode = SwayModeOptions.FirstOrDefault(option =>
                                string.Equals(option.Value, Cfg.BodySwayMode, StringComparison.Ordinal))
                            ?? _selectedSwayMode;

        // AI 设置：下拉选中项跟着配置走，并让会话按新配置重建提示词 / 好感度规则
        ResyncAiSelections();
        Session.ApplyAiSettings();
        Session.ApplyCareSettings();
        Session.ApplyRuntimeSettings();
        Session.ApplyMocapSettings();
        OnPropertyChanged(string.Empty);
    }

    private void OnPetVisibilityChanged(object? sender, EventArgs e) => Ui(() =>
    {
        OnPropertyChanged(nameof(IsPetVisible));
        OnPropertyChanged(nameof(PetButtonText));
        OnPropertyChanged(nameof(PetStateText));
    });

    private void OnSessionStateChanged(object? sender, EventArgs e) => Ui(() =>
    {
        OnPropertyChanged(nameof(IsPetVisible));
        OnPropertyChanged(nameof(PetButtonText));
        OnPropertyChanged(nameof(PetStateText));
    });

    /// <summary>会话的 AI 状态变化（好感度 / 聊天窗 / token 统计 / 状态行）：切回 UI 线程刷新绑定。</summary>
    private void OnAiChatStateChanged(object? sender, EventArgs e) => Ui(() =>
    {
        // 正在由滑杆写好感度时不要回写数值（否则拖动中途会被会话里的四舍五入值抢回去抖动），
        // 其余状态（情绪 / 状态行 / token）照常刷新。
        if (!_aiAffectionUpdating) OnPropertyChanged(nameof(AiAffectionValue));
        OnPropertyChanged(nameof(AiMoodText));
        OnPropertyChanged(nameof(AiMood));
        OnPropertyChanged(nameof(AiAffectionHint));
        OnPropertyChanged(nameof(AiStatusSummaryText));
        OnPropertyChanged(nameof(AiKeyMaskText));
        OnPropertyChanged(nameof(AiTodayTokensText));
    });

    /// <summary>养成服务的状态变化（饱食度 / 金币 / 库存 / 每日任务）：切回 UI 线程刷新绑定。</summary>
    private void OnCareStateChanged(object? sender, EventArgs e) => Ui(RefreshCareState);

    /// <summary>
    /// 养成服务的提示（买 / 卖 / 任务完成发奖 / 金币不足）：写进卡片底部的操作行 + 日志。
    /// 任务完成这类「服务侧才知道」的消息靠它显示，命令失败时也能拿到具体原因。
    /// </summary>
    private void OnCareNoticeRaised(object? sender, CareNoticeEventArgs e) => Ui(() =>
    {
        _careNoticeRevision++;
        CareActionText = e.Text;
        Log("养成：" + e.Text);
    });

    /// <summary>把所有属性都通知一遍（运行时接上 / 摘掉之后用，省得逐个列）。</summary>
    private void RaiseAll() => OnPropertyChanged(string.Empty);

    /// <summary>设置状态栏文本（会话可能在后台线程调用，内部会切回 UI 线程）。</summary>
    public void SetStatus(string text) => Ui(() => StatusText = text);
}
