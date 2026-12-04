using System.Collections.ObjectModel;
using System.Windows.Input;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Tools.Games.Game2048;

namespace YuLiangToolkit.Tools.Games.Game2048.ViewModels;

/// <summary>
/// 「2048」界面 VM：把纯逻辑 <see cref="Game2048Engine"/> 接到 WPF，
/// 负责方向键移动、模式 / 合并规则切换、道具流程、回退栈、最高分与文案。
///
/// <para><b>分工</b>：棋盘规则、随机出块、合成与道具效果全在引擎里；
/// 这里只管「什么时候调用」「界面上显示什么」，方便自检无头验证。</para>
/// </summary>
public sealed class Game2048ViewModel : ToolViewModelBase
{
    /// <summary>每累计多少分随机补一个道具。</summary>
    public const int RewardScoreStep = 1000;

    private const int HistoryLimit = 32;

    private readonly Game2048Engine _engine = new();
    private readonly Game2048Inventory _inventory = new();
    private readonly Random _random = new();
    private readonly List<UndoPoint> _history = new();
    private readonly List<int> _targets = new();

    private Game2048BoardViewState _boardState = Game2048BoardViewState.Empty;
    private Game2048ItemKind? _activeItem;
    private Game2048Mode? _demoModeOverride;

    private bool _showWinOverlay;
    private bool _showGameOverOverlay;
    private bool _winAcknowledged;
    private bool _scoreSaved;
    private bool _newRecord;
    private int _nextRewardScore = RewardScoreStep;

    private string _itemHintText = "";
    private string _lastRewardText = "";

    /// <summary>创建 VM。</summary>
    public Game2048ViewModel() : base(Game2048Config.ToolId)
    {
        Cfg = LoadConfig<Game2048Config>();

        foreach (var definition in Game2048Items.All)
            ItemSlots.Add(new Game2048ItemSlot(definition));

        NewGameCommand = new RelayCommand(_ => NewGame());
        MoveLeftCommand = new RelayCommand(_ => Move(Game2048Direction.Left));
        MoveUpCommand = new RelayCommand(_ => Move(Game2048Direction.Up));
        MoveRightCommand = new RelayCommand(_ => Move(Game2048Direction.Right));
        MoveDownCommand = new RelayCommand(_ => Move(Game2048Direction.Down));
        SelectItemCommand = new RelayCommand(parameter => SelectItem(parameter as Game2048ItemSlot));
        UndoItemCommand = new RelayCommand(_ => UseUndo(), _ => CanUndo);
        OverlayPrimaryCommand = new RelayCommand(_ => HandleOverlayPrimary());
        CancelItemCommand = new RelayCommand(_ => CancelItem());

        StartSession(showReadyMessage: true);
        ApplyDemoIfRequested();
    }

    // ---------------------------------------------------------------- 配置 / 命令

    /// <summary>配置（模式 / 合并规则 / 两种最高分）。</summary>
    public Game2048Config Cfg { get; }

    /// <summary>新开一局。</summary>
    public RelayCommand NewGameCommand { get; }

    /// <summary>四个方向的移动按钮。</summary>
    public RelayCommand MoveLeftCommand { get; }

    /// <summary>上移。</summary>
    public RelayCommand MoveUpCommand { get; }

    /// <summary>右移。</summary>
    public RelayCommand MoveRightCommand { get; }

    /// <summary>下移。</summary>
    public RelayCommand MoveDownCommand { get; }

    /// <summary>点击道具（参数是 <see cref="Game2048ItemSlot"/>）。</summary>
    public RelayCommand SelectItemCommand { get; }

    /// <summary>回退（道具模式下消耗一个「回退」）。</summary>
    public RelayCommand UndoItemCommand { get; }

    /// <summary>结算遮罩上的主按钮。</summary>
    public RelayCommand OverlayPrimaryCommand { get; }

    /// <summary>取消正在瞄准的道具。</summary>
    public RelayCommand CancelItemCommand { get; }

    // ---------------------------------------------------------------- 模式 / 规则

    /// <summary>当前模式（演示环境可临时覆盖，不写配置）。</summary>
    public Game2048Mode Mode => _demoModeOverride ?? Cfg.ModeValue;

    /// <summary>是不是道具模式。</summary>
    public bool IsItemsMode => Mode == Game2048Mode.Items;

    /// <summary>传统模式单选。</summary>
    public bool ClassicModeIsChecked
    {
        get => Mode == Game2048Mode.Classic;
        set
        {
            if (value) SwitchMode(Game2048Mode.Classic);
        }
    }

    /// <summary>道具模式单选。</summary>
    public bool ItemsModeIsChecked
    {
        get => Mode == Game2048Mode.Items;
        set
        {
            if (value) SwitchMode(Game2048Mode.Items);
        }
    }

    /// <summary>单步合并单选。</summary>
    public bool StandardMergeIsChecked
    {
        get => Cfg.MergeRuleValue == Game2048MergeRule.Standard;
        set
        {
            if (value) SetMergeRule(Game2048MergeRule.Standard);
        }
    }

    /// <summary>连锁合并单选。</summary>
    public bool ChainMergeIsChecked
    {
        get => Cfg.MergeRuleValue == Game2048MergeRule.Chain;
        set
        {
            if (value) SetMergeRule(Game2048MergeRule.Chain);
        }
    }

    /// <summary>当前规则的短标签（页头徽标）。</summary>
    public string MergeRuleBadge
        => Cfg.MergeRuleValue == Game2048MergeRule.Chain ? "连锁合并" : "单步合并";

    /// <summary>合并规则的直观说明（用户最关心的就是四个 2 怎么变）。</summary>
    public string MergeRuleHint => Cfg.MergeRuleValue == Game2048MergeRule.Chain
        ? "连锁合并：一行四个 2 往右，本轮会一路合到不能再合，直接变成一个 8。\n"
          + "合成出的新方块也参与本轮，所以很容易滚出大数字，分数也涨得更快。"
        : "单步合并：一行四个 2 往右，先得到两个 4；再按一次右，才会合成一个 8。\n"
          + "这是经典 2048 的节奏，每个方块在一轮移动里最多只合成一次。";

    /// <summary>模式一句话。</summary>
    public string ModeSummary => IsItemsMode
        ? "道具模式：开局送一套道具，每 1000 分再随机补给；炸弹、交换、倍增、遥控合并、洗牌、回退都能用。"
        : "传统模式：不掺道具，纯靠移动和合并冲 2048；最高分单独记录。";

    /// <summary>棋盘下方操作提示。</summary>
    public string FooterHintText => IsItemsMode
        ? "方向键 / WASD 移动 · N 新局 · 1–6 选道具 · Esc 取消道具 · Ctrl+Z 回退"
        : "方向键 / WASD 移动 · N 新局 · 合并规则可在右侧随时切换";

    // ---------------------------------------------------------------- 棋盘 / 数据

    /// <summary>棋盘渲染快照。</summary>
    public Game2048BoardViewState BoardState
    {
        get => _boardState;
        private set => Set(ref _boardState, value);
    }

    /// <summary>分数文本。</summary>
    public string ScoreText => _engine.Score.ToString();

    /// <summary>最高分文本（破纪录时带标记）。</summary>
    public string BestScoreText
        => Cfg.HighScoreFor(Mode).ToString() + (_newRecord ? " · 新纪录" : "");

    /// <summary>最高分标签。</summary>
    public string BestScoreLabel => IsItemsMode ? "道具最高" : "传统最高";

    /// <summary>步数文本。</summary>
    public string MovesText => _engine.Moves.ToString();

    /// <summary>最大数字文本。</summary>
    public string MaxTileText => _engine.MaxTile.ToString();

    /// <summary>合成次数文本。</summary>
    public string MergeCountText => _engine.MergeCount.ToString();

    // ---------------------------------------------------------------- 道具栏

    /// <summary>道具列表（顺序固定，数字键 1~6）。</summary>
    public ObservableCollection<Game2048ItemSlot> ItemSlots { get; } = new();

    /// <summary>道具栏标题（传统模式显示成玩法说明）。</summary>
    public string ItemPanelTitle => IsItemsMode ? "🎒 道具背包" : "🍃 模式说明";

    /// <summary>道具栏顶部摘要。</summary>
    public string ItemSummaryText => IsItemsMode
        ? $"剩余 {_inventory.Total} 个 · 每 {RewardScoreStep} 分随机补给"
        : "传统模式不使用道具";

    /// <summary>积分补给进度（0~1）。</summary>
    public double RewardProgress
    {
        get
        {
            if (!IsItemsMode) return 0;
            var remaining = Math.Max(0, _nextRewardScore - _engine.Score);
            return Math.Clamp(1 - remaining / (double)RewardScoreStep, 0, 1);
        }
    }

    /// <summary>积分补给进度文字。</summary>
    public string RewardProgressText => IsItemsMode
        ? $"下一次补给：{_engine.Score} / {_nextRewardScore} 分"
        : "";

    /// <summary>最近一次补给提示。</summary>
    public string LastRewardText
    {
        get => _lastRewardText;
        private set => Set(ref _lastRewardText, value);
    }

    /// <summary>道具操作提示 / 当前要选什么。</summary>
    public string ItemHintText
    {
        get => _itemHintText;
        private set => Set(ref _itemHintText, value);
    }

    // ---------------------------------------------------------------- 遮罩

    /// <summary>要显示胜利 / 结束遮罩。</summary>
    public bool OverlayVisible => _showWinOverlay || _showGameOverOverlay;

    /// <summary>遮罩标题。</summary>
    public string OverlayTitle => _showWinOverlay ? "🎉 达成 2048！" : "没有可移动的格子了";

    /// <summary>遮罩说明。</summary>
    public string OverlayHint => _showWinOverlay
        ? $"最高数字 {_engine.MaxTile} · 得分 {_engine.Score}。你可以继续往更大的数字冲，也可以开新局。"
        : $"本局得分 {_engine.Score} · 最大数字 {_engine.MaxTile} · 步数 {_engine.Moves}。"
          + (IsItemsMode ? "如果还有「回退」，可以撤销最后一步救回来。" : "");

    /// <summary>主按钮文字。</summary>
    public string OverlayPrimaryText => _showWinOverlay ? "继续挑战" : "再来一局";

    /// <summary>遮罩上要不要显示回退按钮。</summary>
    public bool OverlayUndoVisible => IsItemsMode && _history.Count > 0;

    /// <summary>是否能回退。</summary>
    public bool CanUndo => IsItemsMode && _history.Count > 0 && _inventory.CountOf(Game2048ItemKind.Undo) > 0;

    /// <summary>回退按钮文字（带剩余数量）。</summary>
    public string UndoButtonText => $"⏪ 回退（{_inventory.CountOf(Game2048ItemKind.Undo)}）";

    // ---------------------------------------------------------------- 移动

    /// <summary>按方向移动一次（键盘 / 页面按钮共用）。</summary>
    public void Move(Game2048Direction direction)
    {
        if (OverlayVisible)
        {
            StatusText = "先点「继续挑战」或「再来一局」";
            return;
        }

        if (_activeItem is { } active)
        {
            StatusText = $"正在使用「{Game2048Items.Get(active).Name}」：请点棋盘上的格子，或按 Esc 取消";
            return;
        }

        var undoPoint = CaptureUndoPoint();
        var result = _engine.Move(direction, Cfg.MergeRuleValue);
        if (!result.Moved)
        {
            StatusText = "这个方向没有能移动的方块，换个方向试试";
            return;
        }

        if (IsItemsMode) PushUndo(undoPoint);
        var reward = AwardItemsForScore();
        CheckWinAndGameOver();
        RefreshAll(
            result.MergedIndices,
            result.SpawnedIndex >= 0 ? new[] { result.SpawnedIndex } : Array.Empty<int>());

        var message = result.ScoreGained > 0
            ? $"{DirectionName(direction)} · 合成 +{result.ScoreGained} 分"
            : $"{DirectionName(direction)} · 移动了一步";
        if (reward.Length > 0) message += " · " + reward;
        StatusText = message;
    }

    /// <summary>点棋盘：普通游玩时只提示；道具瞄准时按道具规则消费目标。</summary>
    public void CellClicked(int index)
    {
        if (index is < 0 or >= Game2048Engine.CellCount) return;
        if (OverlayVisible) return;

        if (_activeItem is not { } item)
        {
            StatusText = "用方向键 / WASD 移动方块；道具模式下先点一个道具";
            return;
        }

        switch (item)
        {
            case Game2048ItemKind.Bomb:
                UseBomb(index);
                break;
            case Game2048ItemKind.Swap:
                UseSwap(index);
                break;
            case Game2048ItemKind.Double:
                UseDouble(index);
                break;
            case Game2048ItemKind.RemoteMerge:
                UseRemoteMerge(index);
                break;
        }
    }

    // ---------------------------------------------------------------- 模式 / 规则切换

    private void SwitchMode(Game2048Mode mode)
    {
        if (Mode == mode) return;

        SaveBestIfNeeded();
        _demoModeOverride = null;
        Cfg.Mode = mode == Game2048Mode.Items ? "items" : "classic";
        StartSession(showReadyMessage: true);
        StatusText = mode == Game2048Mode.Items
            ? "已切到道具模式，新开一局；数字键 1–6 选道具"
            : "已切到传统模式，新开一局；专心合并冲 2048";
        Log($"切换模式：{(mode == Game2048Mode.Items ? "道具" : "传统")}");
    }

    private void SetMergeRule(Game2048MergeRule rule)
    {
        if (Cfg.MergeRuleValue == rule)
        {
            NotifyMergeRule();
            return;
        }

        Cfg.MergeRule = rule == Game2048MergeRule.Chain ? "chain" : "standard";
        CancelItem(silent: true);
        NotifyMergeRule();
        StatusText = rule == Game2048MergeRule.Chain
            ? "合并规则：连锁合并（四个 2 一步变 8）"
            : "合并规则：单步合并（四个 2 先变两个 4）";
        Log($"合并规则：{(rule == Game2048MergeRule.Chain ? "连锁" : "单步")}");
    }

    private void NotifyMergeRule()
    {
        OnPropertyChanged(nameof(StandardMergeIsChecked));
        OnPropertyChanged(nameof(ChainMergeIsChecked));
        OnPropertyChanged(nameof(MergeRuleBadge));
        OnPropertyChanged(nameof(MergeRuleHint));
    }

    // ---------------------------------------------------------------- 道具：选择 / 使用

    /// <summary>点击道具格（也是数字键 1~6 的入口）。</summary>
    public void SelectItem(Game2048ItemSlot? slot)
    {
        if (!IsItemsMode || slot is null) return;
        if (OverlayVisible)
        {
            StatusText = "结算中：可以先回退一步，或直接开新局";
            return;
        }
        if (slot.Count <= 0)
        {
            StatusText = $"「{slot.Name}」用完了，攒分等随机补给";
            return;
        }

        switch (slot.Kind)
        {
            case Game2048ItemKind.Undo:
                UseUndo();
                return;
            case Game2048ItemKind.Shuffle:
                UseShuffle();
                return;
        }

        if (_activeItem == slot.Kind)
        {
            CancelItem();
            return;
        }

        _activeItem = slot.Kind;
        _targets.Clear();
        ItemHintText = BuildItemHint(slot.Kind);
        StatusText = $"已选「{slot.Name}」：{Game2048Items.Get(slot.Kind).Description}";
        RefreshItemSlots();
        RefreshBoard();
    }

    /// <summary>按数字键 1~6 选道具。</summary>
    public void SelectItemByIndex(int index)
    {
        if (!IsItemsMode)
        {
            StatusText = "传统模式没有道具，切到「道具模式」才能用";
            return;
        }
        if (index >= 0 && index < ItemSlots.Count) SelectItem(ItemSlots[index]);
    }

    /// <summary>取消当前道具瞄准。</summary>
    public void CancelItem() => CancelItem(silent: false);

    private void CancelItem(bool silent)
    {
        if (_activeItem is null && _targets.Count == 0) return;
        _activeItem = null;
        _targets.Clear();
        ItemHintText = DefaultItemHint();
        if (!silent) StatusText = "已取消道具";
        RefreshItemSlots();
        RefreshBoard();
    }

    private void UseBomb(int index)
    {
        if (_engine.CellAt(index) == 0)
        {
            ItemHintText = "炸弹只能炸非空格子，换一个目标。Esc 取消。";
            return;
        }

        var undo = CaptureUndoPoint();
        if (!_inventory.Use(Game2048ItemKind.Bomb)) return;
        _engine.BombAt(index);
        CommitItemUse(undo, $"💣 炸掉了第 {index / Game2048Engine.Size + 1} 行第 {index % Game2048Engine.Size + 1} 列的数字");
    }

    private void UseSwap(int index)
    {
        if (_engine.CellAt(index) == 0)
        {
            ItemHintText = "交换只能点非空格子，换一个目标。Esc 取消。";
            return;
        }

        if (_targets.Count == 0)
        {
            _targets.Add(index);
            ItemHintText = "🔁 交换：已选第一个数字，再点第二个非空格子。Esc 取消。";
            RefreshBoard();
            return;
        }

        if (_targets[0] == index)
        {
            _targets.Clear();
            ItemHintText = "🔁 交换：已取消第一个目标，重新点两个非空格子。";
            RefreshBoard();
            return;
        }

        var first = _targets[0];
        var undo = CaptureUndoPoint();
        if (!_inventory.Use(Game2048ItemKind.Swap)) return;
        _engine.SwapCells(first, index);
        CommitItemUse(undo, $"🔁 交换了第 {first + 1} 格和第 {index + 1} 格的数字");
    }

    private void UseDouble(int index)
    {
        if (_engine.CellAt(index) == 0)
        {
            ItemHintText = "倍增只能点非空格子，换一个目标。Esc 取消。";
            return;
        }

        var undo = CaptureUndoPoint();
        if (!_inventory.Use(Game2048ItemKind.Double)) return;
        var before = _engine.CellAt(index);
        if (!_engine.DoubleAt(index))
        {
            _inventory.Add(Game2048ItemKind.Double);
            ItemHintText = "这个数字已经大到不能翻倍了，换一个目标。";
            return;
        }

        CommitItemUse(undo, $"✨ 第 {index + 1} 格：{before} → {_engine.CellAt(index)}", new[] { index });
    }

    private void UseRemoteMerge(int index)
    {
        var value = _engine.CellAt(index);
        if (value == 0)
        {
            ItemHintText = "遥控合并只能点非空格子，换一个目标。Esc 取消。";
            return;
        }

        if (_targets.Count == 0)
        {
            _targets.Add(index);
            ItemHintText = $"🎯 遥控合并：已选 {value}，再点一个相同数字。Esc 取消。";
            RefreshBoard();
            return;
        }

        var first = _targets[0];
        var firstValue = _engine.CellAt(first);
        if (first == index)
        {
            _targets.Clear();
            ItemHintText = "🎯 遥控合并：已取消目标，重新点两个相同数字。";
            RefreshBoard();
            return;
        }

        if (firstValue != value)
        {
            _targets.Clear();
            _targets.Add(index);
            ItemHintText = $"🎯 两个数字要相同（{firstValue} ≠ {value}）；已改选 {value}，请再点一个 {value}。";
            RefreshBoard();
            return;
        }
        if (firstValue > int.MaxValue / 2)
        {
            ItemHintText = "这个数字已经大到不能继续合并了，换一组目标。";
            return;
        }

        var undo = CaptureUndoPoint();
        if (!_inventory.Use(Game2048ItemKind.RemoteMerge)) return;
        _engine.RemoteMerge(first, index);
        CommitItemUse(undo, $"🎯 {firstValue} + {value} 隔空合成 {firstValue * 2}", new[] { first });
    }

    private void UseShuffle()
    {
        if (_engine.ToArray().Count(v => v > 0) < 2)
        {
            StatusText = "场上至少要有两个数字才能洗牌";
            return;
        }

        var undo = CaptureUndoPoint();
        if (!_inventory.Use(Game2048ItemKind.Shuffle)) return;
        _engine.ShuffleCells();
        CommitItemUse(undo, "🔀 场上数字重新洗了一遍");
    }

    private void UseUndo()
    {
        if (!IsItemsMode)
        {
            StatusText = "传统模式没有回退，切到道具模式才能用";
            return;
        }
        if (_history.Count == 0)
        {
            StatusText = "还没有可以回退的步骤";
            return;
        }
        if (_inventory.CountOf(Game2048ItemKind.Undo) <= 0)
        {
            StatusText = "「回退」用完了，攒分等随机补给";
            return;
        }

        var point = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        _engine.RestoreState(point.Engine);
        _inventory.Restore(point.Counts);
        _nextRewardScore = point.NextRewardScore;
        _inventory.Use(Game2048ItemKind.Undo);

        _showWinOverlay = false;
        _showGameOverOverlay = false;
        _winAcknowledged = _engine.HasWon;
        _scoreSaved = false;
        _newRecord = false;
        _activeItem = null;
        _targets.Clear();
        ItemHintText = DefaultItemHint();
        LastRewardText = "";
        RefreshAll();
        StatusText = "⏪ 已回退上一步（消耗 1 个回退道具）";
    }

    private void CommitItemUse(
        UndoPoint undo,
        string message,
        IReadOnlyList<int>? mergedIndices = null,
        IReadOnlyList<int>? newTiles = null)
    {
        if (IsItemsMode) PushUndo(undo);
        _activeItem = null;
        _targets.Clear();
        ItemHintText = DefaultItemHint();

        var reward = AwardItemsForScore();
        CheckWinAndGameOver();
        RefreshAll(mergedIndices, newTiles);
        StatusText = reward.Length > 0 ? message + " · " + reward : message;
    }

    private string BuildItemHint(Game2048ItemKind kind) => kind switch
    {
        Game2048ItemKind.Bomb => "💣 炸弹：点一个非空格子，直接炸成空格。Esc 取消。",
        Game2048ItemKind.Swap => "🔁 交换：依次点两个非空格子（0 / 2）。Esc 取消。",
        Game2048ItemKind.Double => "✨ 倍增：点一个非空格子，数字翻倍。Esc 取消。",
        Game2048ItemKind.RemoteMerge => "🎯 遥控合并：点两个相同数字，后点的并进先点的。Esc 取消。",
        Game2048ItemKind.Shuffle => "🔀 洗牌：数字位置重新打乱。",
        Game2048ItemKind.Undo => "⏪ 回退：撤销上一步。",
        _ => "",
    };

    private string DefaultItemHint() => IsItemsMode
        ? "点一个道具，再点棋盘上的格子使用；数字键 1–6 也可以直接选。"
        : "传统模式不使用道具。";

    // ---------------------------------------------------------------- 分数 / 结算

    private string AwardItemsForScore()
    {
        if (!IsItemsMode) return "";

        _lastRewardText = "";
        OnPropertyChanged(nameof(LastRewardText));
        var awards = new List<string>();
        var guard = 0;
        while (_engine.Score >= _nextRewardScore && guard++ < 20)
        {
            var item = _inventory.AddRandom(_random);
            _nextRewardScore += RewardScoreStep;
            if (item is not null) awards.Add($"{item.Glyph}{item.Name} +1");
        }

        RefreshItemSlots();
        OnPropertyChanged(nameof(RewardProgress));
        OnPropertyChanged(nameof(RewardProgressText));
        OnPropertyChanged(nameof(ItemSummaryText));

        if (awards.Count == 0) return "";
        _lastRewardText = "积分补给：" + string.Join("、", awards);
        OnPropertyChanged(nameof(LastRewardText));
        Log(_lastRewardText);
        return _lastRewardText;
    }

    private void CheckWinAndGameOver()
    {
        if (_engine.HasWon && !_winAcknowledged)
        {
            _winAcknowledged = true;
            _showWinOverlay = true;
            _showGameOverOverlay = false;
            SaveBestIfNeeded();
            RefreshOverlay();
            return;
        }

        if (_engine.IsGameOver && !_showGameOverOverlay)
        {
            _showGameOverOverlay = true;
            SaveBestIfNeeded();
            RefreshOverlay();
        }
    }

    private void HandleOverlayPrimary()
    {
        if (_showWinOverlay)
        {
            _showWinOverlay = false;
            if (_engine.IsGameOver) _showGameOverOverlay = true;
            StatusText = _showGameOverOverlay ? "没有可移动的格子了" : "继续挑战更高分";
            RefreshOverlay();
            return;
        }

        if (_showGameOverOverlay) NewGame();
    }

    private bool SaveBestIfNeeded()
    {
        if (_scoreSaved) return _newRecord;
        _scoreSaved = true;
        var record = Cfg.SubmitHighScore(Mode, _engine.Score);
        if (record) _newRecord = true;
        OnPropertyChanged(nameof(BestScoreText));
        if (record) Log($"新的最高分：{_engine.Score}（{ModeName}）");
        return record;
    }

    // ---------------------------------------------------------------- 新局 / 刷新

    /// <summary>新开一局（道具模式重新发初始道具）。</summary>
    public void NewGame()
    {
        SaveBestIfNeeded();
        StartSession(showReadyMessage: true);
        StatusText = IsItemsMode
            ? "道具模式新局：方向键移动，数字键 1–6 选道具"
            : "传统模式新局：方向键 / WASD 移动，目标 2048";
        Log($"新开一局（{ModeName} · {MergeRuleName}）");
    }

    private void StartSession(bool showReadyMessage)
    {
        _engine.Reset();
        _inventory.Reset();
        _history.Clear();
        _nextRewardScore = RewardScoreStep;
        _showWinOverlay = false;
        _showGameOverOverlay = false;
        _winAcknowledged = false;
        _scoreSaved = false;
        _newRecord = false;
        _activeItem = null;
        _targets.Clear();
        LastRewardText = "";
        ItemHintText = DefaultItemHint();

        RefreshAll();
        if (showReadyMessage)
            StatusText = IsItemsMode
                ? "道具模式：方向键 / WASD 移动，数字键 1–6 选道具"
                : "传统模式：方向键 / WASD 移动，相同数字相撞就合成";
    }

    private void RefreshAll(
        IReadOnlyList<int>? mergedIndices = null,
        IReadOnlyList<int>? newTiles = null)
    {
        RefreshBoard(mergedIndices, newTiles);
        RefreshStats();
        RefreshItemSlots();
        RefreshOverlay();
        OnPropertyChanged(nameof(IsItemsMode));
        OnPropertyChanged(nameof(ClassicModeIsChecked));
        OnPropertyChanged(nameof(ItemsModeIsChecked));
        OnPropertyChanged(nameof(ModeSummary));
        OnPropertyChanged(nameof(FooterHintText));
        OnPropertyChanged(nameof(BestScoreLabel));
        OnPropertyChanged(nameof(RewardProgress));
        OnPropertyChanged(nameof(RewardProgressText));
        OnPropertyChanged(nameof(ItemPanelTitle));
        OnPropertyChanged(nameof(ItemSummaryText));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshBoard(
        IReadOnlyList<int>? mergedIndices = null,
        IReadOnlyList<int>? newTiles = null)
    {
        BoardState = new Game2048BoardViewState
        {
            Cells = _engine.ToArray(),
            SelectedCells = _targets.ToHashSet(),
            MergedCells = mergedIndices?.ToHashSet() ?? new HashSet<int>(),
            NewCells = newTiles?.ToHashSet() ?? new HashSet<int>(),
        };
    }

    private void RefreshStats()
    {
        OnPropertyChanged(nameof(ScoreText));
        OnPropertyChanged(nameof(BestScoreText));
        OnPropertyChanged(nameof(MovesText));
        OnPropertyChanged(nameof(MaxTileText));
        OnPropertyChanged(nameof(MergeCountText));
    }

    private void RefreshItemSlots()
    {
        foreach (var slot in ItemSlots)
        {
            slot.SetCount(_inventory.CountOf(slot.Kind));
            slot.SetSelected(_activeItem == slot.Kind);
            slot.SetAvailable(IsItemsMode && !OverlayVisible && slot.Count > 0);
        }
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoButtonText));
    }

    private void RefreshOverlay()
    {
        OnPropertyChanged(nameof(OverlayVisible));
        OnPropertyChanged(nameof(OverlayTitle));
        OnPropertyChanged(nameof(OverlayHint));
        OnPropertyChanged(nameof(OverlayPrimaryText));
        OnPropertyChanged(nameof(OverlayUndoVisible));
        OnPropertyChanged(nameof(CanUndo));
        // 遮罩出现 / 消失会影响道具按钮可用性。
        foreach (var slot in ItemSlots)
            slot.SetAvailable(IsItemsMode && !OverlayVisible && slot.Count > 0);
        CommandManager.InvalidateRequerySuggested();
    }

    // ---------------------------------------------------------------- 回退 / 演示

    private UndoPoint CaptureUndoPoint() => new(
        _engine.CaptureState(),
        _inventory.Capture(),
        _nextRewardScore);

    private void PushUndo(UndoPoint point)
    {
        if (!IsItemsMode) return;
        _history.Add(point);
        while (_history.Count > HistoryLimit) _history.RemoveAt(0);
    }

    private string ModeName => IsItemsMode ? "道具模式" : "传统模式";

    private string MergeRuleName => Cfg.MergeRuleValue == Game2048MergeRule.Chain ? "连锁合并" : "单步合并";

    private static string DirectionName(Game2048Direction direction) => direction switch
    {
        Game2048Direction.Left => "← 左移",
        Game2048Direction.Up => "↑ 上移",
        Game2048Direction.Right => "→ 右移",
        Game2048Direction.Down => "↓ 下移",
        _ => "移动",
    };

    /// <summary>
    /// 截图 / 演示：<c>YLT_2048_DEMO=1</c> 摆一局像玩到一半的棋盘；
    /// <c>YLT_2048_DEMO=items</c> 同时临时切到道具模式（不写配置）。
    /// </summary>
    private void ApplyDemoIfRequested()
    {
        var demo = Environment.GetEnvironmentVariable("YLT_2048_DEMO");
        if (string.IsNullOrWhiteSpace(demo)) return;

        if (demo.Equals("items", StringComparison.OrdinalIgnoreCase))
        {
            _demoModeOverride = Game2048Mode.Items;
            StartSession(showReadyMessage: false);
        }

        _engine.LoadBoard(new[]
        {
            2, 4, 8, 16,
            4, 8, 16, 32,
            2, 16, 64, 128,
            4, 32, 128, 256,
        }, score: 6420);

        _inventory.Reset();
        _inventory.Add(Game2048ItemKind.Bomb, 1);
        _inventory.Add(Game2048ItemKind.Double, 2);
        _nextRewardScore = 7000;
        _showWinOverlay = false;
        _showGameOverOverlay = false;
        _scoreSaved = true;
        ItemHintText = DefaultItemHint();
        RefreshAll();
        StatusText = "演示棋盘（YLT_2048_DEMO）";
    }

    /// <summary>回退点：棋盘 + 道具数量 + 下一次补给分数。</summary>
    private sealed record UndoPoint(
        Game2048EngineState Engine,
        int[] Counts,
        int NextRewardScore);
}
