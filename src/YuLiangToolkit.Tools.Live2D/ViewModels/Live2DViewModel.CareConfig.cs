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
    // ---------- 配置：总开关 / 饱食度 ----------

    /// <summary>养成系统总开关（关掉 = 不会饿、不显示投喂 / 金币 / 每日任务入口）。</summary>
    public bool PetCareEnabled
    {
        get => Cfg.PetCareEnabled;
        set
        {
            if (Cfg.PetCareEnabled == value) return;
            Cfg.PetCareEnabled = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：已开启（饱食度 / 金币 / 每日任务）" : "养成：已关闭（不会饿、任务不发奖励）");
        }
    }

    /// <summary>饱食度自然模式：按小时自然下降（关掉 = 只有手动 / 吃饭改）。</summary>
    public bool PetFullnessNatural
    {
        get => Cfg.PetFullnessNatural;
        set
        {
            if (Cfg.PetFullnessNatural == value) return;
            Cfg.PetFullnessNatural = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：饱食度自然模式开启（按小时掉）" : "养成：饱食度自然模式关闭（只有手动 / 吃饭改）");
        }
    }

    /// <summary>锁定饱食度：时间 / 吃饭都不改它，只有手动拖动 / 输入能改。</summary>
    public bool PetFullnessLocked
    {
        get => Cfg.PetFullnessLocked;
        set
        {
            if (Cfg.PetFullnessLocked == value) return;
            Cfg.PetFullnessLocked = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：饱食度已锁定（时间 / 吃饭都不改）" : "养成：饱食度锁定已解除");
        }
    }

    /// <summary>每小时掉多少饱食度（0 ~ 20，默认 4 = 约 25 小时从满到饿）。</summary>
    public double PetFullnessDecayPerHour
    {
        get => Math.Clamp(Cfg.PetFullnessDecayPerHour, 0, 20);
        set
        {
            var clamped = Math.Clamp(value, 0, 20);
            if (Math.Abs(Cfg.PetFullnessDecayPerHour - clamped) < 0.05) return;
            Cfg.PetFullnessDecayPerHour = clamped;
            OnPropertyChanged();
            Session.ApplyCareSettings();
        }
    }

    /// <summary>很饿阈值：饱食度低于它算「很饿」并主动说话（0 ~ 100，默认 25）。</summary>
    public double PetHungryThreshold
    {
        get => Math.Clamp(Cfg.PetHungryThreshold, 0, 100);
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (Math.Abs(Cfg.PetHungryThreshold - clamped) < 0.05) return;
            Cfg.PetHungryThreshold = clamped;
            OnPropertyChanged();
            Session.ApplyCareSettings();
        }
    }

    /// <summary>很饿时每隔多少分钟主动说一句（1 ~ 240，默认 8）。</summary>
    public double PetHungryReminderMinutes
    {
        get => Math.Clamp(Cfg.PetHungryReminderMinutes, 1, 240);
        set
        {
            var clamped = Math.Clamp(value, 1, 240);
            if (Math.Abs(Cfg.PetHungryReminderMinutes - clamped) < 0.05) return;
            Cfg.PetHungryReminderMinutes = clamped;
            OnPropertyChanged();
            Session.ApplyCareSettings();
        }
    }

    /// <summary>很饿的时候是否主动说话求投喂。</summary>
    public bool PetHungryReminderEnabled
    {
        get => Cfg.PetHungryReminderEnabled;
        set
        {
            if (Cfg.PetHungryReminderEnabled == value) return;
            Cfg.PetHungryReminderEnabled = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：很饿时主动说话已开启" : "养成：很饿时主动说话已关闭");
        }
    }

    // ---------- 配置：金币 / 每日任务 ----------

    /// <summary>金币自然模式：每日任务完成自动发币（关掉 = 只统计进度，金币只能手动改）。</summary>
    public bool PetCoinsNatural
    {
        get => Cfg.PetCoinsNatural;
        set
        {
            if (Cfg.PetCoinsNatural == value) return;
            Cfg.PetCoinsNatural = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：金币自然模式开启（任务完成自动发币）" : "养成：金币自然模式关闭（任务只统计进度）");
        }
    }

    /// <summary>锁定金币：任务奖励 / 消费都不改它，只有手动输入能改。</summary>
    public bool PetCoinsLocked
    {
        get => Cfg.PetCoinsLocked;
        set
        {
            if (Cfg.PetCoinsLocked == value) return;
            Cfg.PetCoinsLocked = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：金币已锁定（任务奖励 / 买饭团都不改）" : "养成：金币锁定已解除");
        }
    }

    /// <summary>每日任务是否自动统计进度 / 发奖励。</summary>
    public bool PetDailyTasksEnabled
    {
        get => Cfg.PetDailyTasksEnabled;
        set
        {
            if (Cfg.PetDailyTasksEnabled == value) return;
            Cfg.PetDailyTasksEnabled = value;
            OnPropertyChanged();
            Session.ApplyCareSettings();
            Log(value ? "养成：每日任务已开启" : "养成：每日任务已关闭（不再统计 / 发奖）");
        }
    }

    // ---------- 只读状态（数值随服务刷新） ----------

    /// <summary>当前饱食度 0 ~ 100（滑杆 / 吃饭 / 自然掉值都改它）。</summary>
    public double CareFullness
    {
        get
        {
            try { return Session.Care.Fullness; }
            catch { return 0; }
        }
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            _careFullnessUpdating = true;
            try
            {
                Session.Care.SetFullness(clamped);
            }
            catch (Exception ex)
            {
                Log("设置饱食度失败：" + ex.Message);
            }
            finally
            {
                _careFullnessUpdating = false;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(CareTierText));
        }
    }

    /// <summary>当前金币（0 ~ 100000；任务奖励 / 买饭团 / 手动输入都改它）。</summary>
    public int CareCoins
    {
        get
        {
            try { return Session.Care.Coins; }
            catch { return 0; }
        }
        set
        {
            try
            {
                Session.Care.SetCoins(Math.Clamp(value, 0, 100000));
            }
            catch (Exception ex)
            {
                Log("设置金币失败：" + ex.Message);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(CareTaskText));
        }
    }

    /// <summary>饱食度档位中文（很饿 / 没吃饱 / 正常 / 很饱）。</summary>
    public string CareTierText
    {
        get
        {
            try { return Session.Care.TierText; }
            catch { return "—"; }
        }
    }

    /// <summary>养成状态的一句话（「饱食 72%（正常）· 🪙 35 · 饭团 2 · 今日任务 1/3」）。</summary>
    public string CareStatusText
    {
        get
        {
            try { return Session.Care.StatusText; }
            catch { return "养成状态：未就绪"; }
        }
    }

    /// <summary>四种饭团库存的一句话（「库存：三角形 1 · 球形 0 · 太鼓 1 · 俵形 0」）。</summary>
    public string CareInventoryText
    {
        get
        {
            try
            {
                var care = Session.Care;
                var parts = new List<string>(RiceBallCatalog.Count);
                foreach (var food in RiceBallCatalog.Foods)
                {
                    parts.Add($"{CareFoodShortName(food)} {care.GetInventory(food.Kind)}");
                }

                return "库存：" + string.Join(" · ", parts);
            }
            catch
            {
                return "库存：—";
            }
        }
    }

    /// <summary>今日任务完成数（「今日任务 1/3」）。</summary>
    public string CareTaskText
    {
        get
        {
            try { return $"今日任务 {Session.Care.CompletedTaskCount}/{DailyTaskCatalog.Count}"; }
            catch { return $"今日任务 0/{DailyTaskCatalog.Count}"; }
        }
    }

    /// <summary>最近一次操作 / 提示的结果（买饭团、扔出去、任务完成发奖都会写这里）。</summary>
    public string CareActionText
    {
        get => _careActionText;
        private set => Set(ref _careActionText, value);
    }

    /// <summary>饭团商店的 4 行（形状 / 名字 / 价格 / 回复数值 / 库存）。</summary>
    public ObservableCollection<RiceBallRowViewModel> CareFoods { get; } = new();

    /// <summary>今日任务的 3 行（进度 / 奖励 / 是否完成）。</summary>
    public ObservableCollection<DailyTaskRowViewModel> CareTasks { get; } = new();

    /// <summary>把目录里的饭团 / 每日任务建成固定行（目录是静态的，刷新只改文本，不重建集合）。</summary>
    private void BuildCareRows()
    {
        CareFoods.Clear();
        foreach (var food in RiceBallCatalog.Foods)
        {
            CareFoods.Add(new RiceBallRowViewModel(food, GetCareInventorySafe(food.Kind)));
        }

        CareTasks.Clear();
        foreach (var task in DailyTaskCatalog.Tasks)
        {
            CareTasks.Add(new DailyTaskRowViewModel(task,
                GetCareProgressSafe(task.Kind),
                IsCareTaskRewardedSafe(task.Kind)));
        }
    }

    /// <summary>订阅养成服务的状态 / 提示事件（只订一次；服务没就绪就等下次）。</summary>
    private void EnsureCareSubscribed()
    {
        if (_careSubscribed) return;
        try
        {
            var care = Session.Care;
            care.StateChanged += OnCareStateChanged;
            care.NoticeRaised += OnCareNoticeRaised;
            _careSubscribed = true;
        }
        catch (Exception ex)
        {
            Log("养成服务暂不可用：" + ex.Message);
        }
    }

    /// <summary>
    /// 页面 Loaded 后调用（会话已完成 Activate）：订阅养成事件并刷新一次数值。
    /// 与 <see cref="ReloadAiApiKey"/> 同一套路 —— 页面首次加载时服务可能还没就绪。
    /// </summary>
    public void ReloadCare()
    {
        EnsureCareSubscribed();
        RefreshCareState();
    }

    /// <summary>
    /// 刷新养成状态（饱食度 / 金币 / 档位 / 状态行 / 库存 / 任务进度），
    /// 同时把配置型属性也通知一遍（「重建配置」把默认值原地改回时不用重开页面）。
    /// </summary>
    private void RefreshCareState()
    {
        if (!_careFullnessUpdating) OnPropertyChanged(nameof(CareFullness));
        OnPropertyChanged(nameof(CareCoins));
        OnPropertyChanged(nameof(CareTierText));
        OnPropertyChanged(nameof(CareStatusText));
        OnPropertyChanged(nameof(CareInventoryText));
        OnPropertyChanged(nameof(CareTaskText));

        OnPropertyChanged(nameof(PetCareEnabled));
        OnPropertyChanged(nameof(PetFullnessNatural));
        OnPropertyChanged(nameof(PetFullnessLocked));
        OnPropertyChanged(nameof(PetFullnessDecayPerHour));
        OnPropertyChanged(nameof(PetCoinsNatural));
        OnPropertyChanged(nameof(PetCoinsLocked));
        OnPropertyChanged(nameof(PetDailyTasksEnabled));
        OnPropertyChanged(nameof(PetHungryReminderEnabled));
        OnPropertyChanged(nameof(PetHungryThreshold));
        OnPropertyChanged(nameof(PetHungryReminderMinutes));

        try
        {
            var care = Session.Care;
            foreach (var row in CareFoods)
            {
                row.UpdateInventory(care.GetInventory(row.Kind));
            }

            foreach (var row in CareTasks)
            {
                row.Update(care.GetTaskProgress(row.Kind), care.IsTaskRewarded(row.Kind));
            }
        }
        catch
        {
            // 服务还没就绪：保留上一次的展示，不打断其它刷新
        }
    }
}
