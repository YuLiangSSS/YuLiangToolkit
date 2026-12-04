namespace YuLiangToolkit.Tools.Games.Game2048;

/// <summary>2048 的游玩模式。</summary>
public enum Game2048Mode
{
    /// <summary>传统模式：不使用任何道具。</summary>
    Classic,

    /// <summary>道具模式：可以使用炸弹、交换等道具。</summary>
    Items,
}

/// <summary>同一行 / 列在一步移动里的合并规则。</summary>
public enum Game2048MergeRule
{
    /// <summary>单步合并：每个方块在一次移动里最多参与一次合成（经典 2048）。</summary>
    Standard,

    /// <summary>连锁合并：合成出的新方块继续参与本轮合成，直到不能再合。</summary>
    Chain,
}

/// <summary>移动方向。</summary>
public enum Game2048Direction
{
    /// <summary>向左。</summary>
    Left,

    /// <summary>向上。</summary>
    Up,

    /// <summary>向右。</summary>
    Right,

    /// <summary>向下。</summary>
    Down,
}

/// <summary>道具种类。</summary>
public enum Game2048ItemKind
{
    /// <summary>炸弹：炸掉一个指定格子。</summary>
    Bomb,

    /// <summary>交换：交换两个数字的位置。</summary>
    Swap,

    /// <summary>倍增：把一个数字翻倍。</summary>
    Double,

    /// <summary>遥控合并：把两个相同数字隔空合成。</summary>
    RemoteMerge,

    /// <summary>洗牌：重新排列场上所有数字的位置。</summary>
    Shuffle,

    /// <summary>回退：撤销上一步操作。</summary>
    Undo,
}

/// <summary>一种道具的静态说明。</summary>
public sealed record Game2048ItemDefinition(
    Game2048ItemKind Kind,
    string Name,
    string Glyph,
    string Shortcut,
    int TargetCount,
    string Description);

/// <summary>道具目录（顺序就是界面顺序，也是数字键 1~6 的顺序）。</summary>
public static class Game2048Items
{
    /// <summary>全部道具。</summary>
    public static IReadOnlyList<Game2048ItemDefinition> All { get; } = new[]
    {
        new Game2048ItemDefinition(
            Game2048ItemKind.Bomb, "炸弹", "💣", "1", 1,
            "点一个非空格子，把这个数字直接炸成空格。"),
        new Game2048ItemDefinition(
            Game2048ItemKind.Swap, "交换", "🔁", "2", 2,
            "依次点两个非空格子，交换它们的数字位置。"),
        new Game2048ItemDefinition(
            Game2048ItemKind.Double, "倍增", "✨", "3", 1,
            "点一个非空格子，让它的数字翻倍；翻出 2048 也算达成目标。"),
        new Game2048ItemDefinition(
            Game2048ItemKind.RemoteMerge, "遥控合并", "🎯", "4", 2,
            "点两个相同数字，后点的并进先点的，隔多远都能合。"),
        new Game2048ItemDefinition(
            Game2048ItemKind.Shuffle, "洗牌", "🔀", "5", 0,
            "重新排列场上所有数字的位置，数字本身不变。"),
        new Game2048ItemDefinition(
            Game2048ItemKind.Undo, "回退", "⏪", "6", 0,
            "撤销上一步移动或道具操作，连游戏结束都能救回来。"),
    };

    /// <summary>按种类取说明。</summary>
    public static Game2048ItemDefinition Get(Game2048ItemKind kind)
        => All.First(item => item.Kind == kind);

    /// <summary>新开一局时每种道具的初始数量。</summary>
    public static int DefaultCount(Game2048ItemKind kind) => kind switch
    {
        Game2048ItemKind.Bomb => 2,
        Game2048ItemKind.Swap => 2,
        Game2048ItemKind.Double => 1,
        Game2048ItemKind.RemoteMerge => 1,
        Game2048ItemKind.Shuffle => 1,
        Game2048ItemKind.Undo => 2,
        _ => 0,
    };
}

/// <summary>道具背包：只负责数量增减与随机补给，不碰棋盘。</summary>
public sealed class Game2048Inventory
{
    /// <summary>每种道具最多囤几个。</summary>
    public const int MaxPerItem = 9;

    private readonly int[] _counts = new int[Game2048Items.All.Count];

    /// <summary>新开一局：恢复初始配置。</summary>
    public void Reset()
    {
        for (var i = 0; i < _counts.Length; i++)
            _counts[i] = Game2048Items.DefaultCount(Game2048Items.All[i].Kind);
    }

    /// <summary>某种道具还有几个。</summary>
    public int CountOf(Game2048ItemKind kind)
    {
        var index = IndexOf(kind);
        return index >= 0 ? _counts[index] : 0;
    }

    /// <summary>消耗一个道具；数量不足返回 false。</summary>
    public bool Use(Game2048ItemKind kind)
    {
        var index = IndexOf(kind);
        if (index < 0 || _counts[index] <= 0) return false;
        _counts[index]--;
        return true;
    }

    /// <summary>增加道具（不超过上限），返回实际增加数量。</summary>
    public int Add(Game2048ItemKind kind, int amount = 1)
    {
        var index = IndexOf(kind);
        if (index < 0 || amount <= 0) return 0;
        var before = _counts[index];
        _counts[index] = Math.Min(MaxPerItem, before + amount);
        return _counts[index] - before;
    }

    /// <summary>随机补一个还没满的道具；全满返回 null。</summary>
    public Game2048ItemDefinition? AddRandom(Random random)
    {
        var candidates = Game2048Items.All.Where(item => CountOf(item.Kind) < MaxPerItem).ToArray();
        if (candidates.Length == 0) return null;
        var picked = candidates[random.Next(candidates.Length)];
        Add(picked.Kind);
        return picked;
    }

    /// <summary>所有道具总数。</summary>
    public int Total => _counts.Sum();

    /// <summary>导出数量快照（回退用）。</summary>
    public int[] Capture() => (int[])_counts.Clone();

    /// <summary>恢复数量快照（长度不符时忽略）。</summary>
    public void Restore(IReadOnlyList<int> counts)
    {
        if (counts.Count != _counts.Length) return;
        for (var i = 0; i < _counts.Length; i++)
            _counts[i] = Math.Clamp(counts[i], 0, MaxPerItem);
    }

    private static int IndexOf(Game2048ItemKind kind)
    {
        for (var i = 0; i < Game2048Items.All.Count; i++)
        {
            if (Game2048Items.All[i].Kind == kind) return i;
        }
        return -1;
    }
}

/// <summary>一次移动的结果（给 ViewModel 做动画 / 文案，不参与规则）。</summary>
public sealed record Game2048MoveResult(
    bool Moved,
    int ScoreGained,
    int MergedTileCount,
    IReadOnlyList<int> MergedIndices,
    int SpawnedIndex,
    bool ReachedTarget,
    bool IsGameOver)
{
    /// <summary>没有发生移动时的空结果。</summary>
    public static Game2048MoveResult NoMove { get; } = new(
        false, 0, 0, Array.Empty<int>(), -1, false, false);
}

/// <summary>引擎快照（回退用，所有数组都是拷贝）。</summary>
public sealed record Game2048EngineState(
    int[] Cells,
    int Score,
    int Moves,
    int MergeCount,
    bool HasWon,
    bool IsGameOver);

/// <summary>
/// 2048 纯逻辑引擎：4×4 棋盘、随机出块、可切换的单步 / 连锁合并、计分与道具操作。
///
/// <para><b>为什么独立</b>：棋盘规则不依赖 WPF，自检可以无头跑；
/// ViewModel 只负责文案 / 道具流程 / 界面状态，不自己算格子。</para>
/// </summary>
public sealed class Game2048Engine
{
    /// <summary>棋盘边长。</summary>
    public const int Size = 4;

    /// <summary>棋盘总格数。</summary>
    public const int CellCount = Size * Size;

    /// <summary>达成目标。</summary>
    public const int TargetValue = 2048;

    private readonly Random _random;
    private readonly int[,] _cells = new int[Size, Size];

    /// <summary>创建引擎并直接开一局（空棋盘 + 两块初始数字）。</summary>
    public Game2048Engine(Random? random = null)
    {
        _random = random ?? new Random();
        Reset();
    }

    /// <summary>当前分数。</summary>
    public int Score { get; private set; }

    /// <summary>有效移动步数（一次方向键且棋盘有变化算一步）。</summary>
    public int Moves { get; private set; }

    /// <summary>累计合成次数（连锁合并里的每一段都算一次）。</summary>
    public int MergeCount { get; private set; }

    /// <summary>本局是否已经出现过 2048。</summary>
    public bool HasWon { get; private set; }

    /// <summary>是否已经无路可走。</summary>
    public bool IsGameOver { get; private set; }

    /// <summary>当前最大数字。</summary>
    public int MaxTile
    {
        get
        {
            var max = 0;
            foreach (var value in _cells) max = Math.Max(max, value);
            return max;
        }
    }

    /// <summary>空棋盘 + 两块初始 2 / 4。</summary>
    public void Reset()
    {
        Array.Clear(_cells);
        Score = 0;
        Moves = 0;
        MergeCount = 0;
        HasWon = false;
        IsGameOver = false;
        AddRandomTile();
        AddRandomTile();
    }

    /// <summary>按行优先填入测试 / 演示棋盘（不足 16 格抛异常，越界负数按 0）。</summary>
    public void LoadBoard(IReadOnlyList<int> values, int score = 0)
    {
        if (values.Count != CellCount)
            throw new ArgumentException($"棋盘必须是 {CellCount} 格。", nameof(values));

        for (var index = 0; index < CellCount; index++)
        {
            var value = values[index];
            _cells[index / Size, index % Size] = value > 0 ? value : 0;
        }

        Score = Math.Max(0, score);
        Moves = 0;
        MergeCount = 0;
        HasWon = MaxTile >= TargetValue;
        IsGameOver = !HasAvailableMove();
    }

    /// <summary>取某一格（越界返回 0）。</summary>
    public int CellAt(int row, int column)
        => row is >= 0 and < Size && column is >= 0 and < Size ? _cells[row, column] : 0;

    /// <summary>按行优先下标取格。</summary>
    public int CellAt(int index)
        => index is >= 0 and < CellCount ? _cells[index / Size, index % Size] : 0;

    /// <summary>按行优先导出棋盘（拷贝）。</summary>
    public int[] ToArray()
    {
        var result = new int[CellCount];
        for (var row = 0; row < Size; row++)
        {
            for (var column = 0; column < Size; column++)
                result[row * Size + column] = _cells[row, column];
        }
        return result;
    }

    /// <summary>空格下标（行优先）。</summary>
    public IReadOnlyList<int> EmptyIndices()
    {
        var result = new List<int>(CellCount);
        for (var index = 0; index < CellCount; index++)
        {
            if (CellAt(index) == 0) result.Add(index);
        }
        return result;
    }

    /// <summary>是否还能移动（有空格，或上下 / 左右有相同数字）。</summary>
    public bool HasAvailableMove()
    {
        for (var row = 0; row < Size; row++)
        {
            for (var column = 0; column < Size; column++)
            {
                var value = _cells[row, column];
                if (value == 0) return true;
                if (column + 1 < Size && _cells[row, column + 1] == value) return true;
                if (row + 1 < Size && _cells[row + 1, column] == value) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 按方向移动一次。成功时默认在随机空格生成一个新数字（90% 2、10% 4）。
    /// <paramref name="spawnTile"/> 仅供自检关掉随机出块，正常游玩不要传 false。
    /// </summary>
    public Game2048MoveResult Move(
        Game2048Direction direction,
        Game2048MergeRule mergeRule = Game2048MergeRule.Standard,
        bool spawnTile = true)
    {
        var moved = false;
        var scoreBefore = Score;
        var mergeCountBefore = MergeCount;
        var mergedPositions = new HashSet<int>();

        for (var line = 0; line < Size; line++)
        {
            var coordinates = CoordinatesOfLine(direction, line);
            if (ProcessLine(coordinates, mergeRule, mergedPositions)) moved = true;
        }

        if (!moved)
        {
            // 正常不会发生，但把两个累计值兜回移动前，避免未来改算法时出现半截状态。
            Score = scoreBefore;
            MergeCount = mergeCountBefore;
            return Game2048MoveResult.NoMove;
        }

        Moves++;
        var spawned = spawnTile ? AddRandomTile() : -1;
        if (MaxTile >= TargetValue) HasWon = true;
        IsGameOver = !HasAvailableMove();

        return new Game2048MoveResult(
            true,
            Score - scoreBefore,
            MergeCount - mergeCountBefore,
            mergedPositions.OrderBy(i => i).ToArray(),
            spawned,
            HasWon,
            IsGameOver);
    }

    /// <summary>炸弹：把指定非空格炸成空。</summary>
    public bool BombAt(int index)
    {
        if (index is < 0 or >= CellCount || CellAt(index) == 0) return false;
        _cells[index / Size, index % Size] = 0;
        IsGameOver = !HasAvailableMove();
        return true;
    }

    /// <summary>交换两个非空格的数字。</summary>
    public bool SwapCells(int first, int second)
    {
        if (first == second || first is < 0 or >= CellCount || second is < 0 or >= CellCount) return false;
        var firstValue = CellAt(first);
        var secondValue = CellAt(second);
        if (firstValue == 0 || secondValue == 0) return false;

        _cells[first / Size, first % Size] = secondValue;
        _cells[second / Size, second % Size] = firstValue;
        IsGameOver = !HasAvailableMove();
        return true;
    }

    /// <summary>倍增：指定非空格数字 ×2，并按新数字加分。</summary>
    public bool DoubleAt(int index)
    {
        if (index is < 0 or >= CellCount) return false;
        var value = CellAt(index);
        if (value <= 0 || value > int.MaxValue / 2) return false;

        var doubled = value * 2;
        _cells[index / Size, index % Size] = doubled;
        Score += doubled;
        if (doubled >= TargetValue) HasWon = true;
        IsGameOver = !HasAvailableMove();
        return true;
    }

    /// <summary>遥控合并：两个相同数字隔空合到 first 上（first 翻倍，second 清空）。</summary>
    public bool RemoteMerge(int first, int second)
    {
        if (first == second || first is < 0 or >= CellCount || second is < 0 or >= CellCount) return false;
        var firstValue = CellAt(first);
        var secondValue = CellAt(second);
        if (firstValue <= 0 || firstValue != secondValue || firstValue > int.MaxValue / 2) return false;

        var doubled = firstValue * 2;
        _cells[first / Size, first % Size] = doubled;
        _cells[second / Size, second % Size] = 0;
        Score += doubled;
        MergeCount++;
        if (doubled >= TargetValue) HasWon = true;
        IsGameOver = !HasAvailableMove();
        return true;
    }

    /// <summary>洗牌：只重排场上已有数字的位置，不增不减。</summary>
    public bool ShuffleCells()
    {
        var occupied = new List<int>();
        var values = new List<int>();
        for (var index = 0; index < CellCount; index++)
        {
            var value = CellAt(index);
            if (value == 0) continue;
            occupied.Add(index);
            values.Add(value);
        }

        if (occupied.Count < 2) return false;

        for (var i = values.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }

        for (var i = 0; i < occupied.Count; i++)
            _cells[occupied[i] / Size, occupied[i] % Size] = values[i];

        IsGameOver = !HasAvailableMove();
        return true;
    }

    /// <summary>导出回退快照。</summary>
    public Game2048EngineState CaptureState()
        => new(ToArray(), Score, Moves, MergeCount, HasWon, IsGameOver);

    /// <summary>恢复回退快照。</summary>
    public void RestoreState(Game2048EngineState state)
    {
        if (state.Cells.Length != CellCount)
            throw new ArgumentException($"快照必须是 {CellCount} 格。", nameof(state));

        for (var index = 0; index < CellCount; index++)
            _cells[index / Size, index % Size] = state.Cells[index];

        Score = state.Score;
        Moves = state.Moves;
        MergeCount = state.MergeCount;
        HasWon = state.HasWon;
        IsGameOver = state.IsGameOver;
    }

    // ---------------------------------------------------------------- 内部

    private int AddRandomTile()
    {
        var empty = EmptyIndices();
        if (empty.Count == 0) return -1;

        var index = empty[_random.Next(empty.Count)];
        _cells[index / Size, index % Size] = _random.NextDouble() < 0.9 ? 2 : 4;
        return index;
    }

    /// <summary>取一条线的坐标：从“目标边”往“反方向”数，方便统一压缩。</summary>
    private static (int Row, int Column)[] CoordinatesOfLine(Game2048Direction direction, int line)
    {
        var coords = new (int Row, int Column)[Size];
        for (var i = 0; i < Size; i++)
        {
            coords[i] = direction switch
            {
                Game2048Direction.Left => (line, i),
                Game2048Direction.Right => (line, Size - 1 - i),
                Game2048Direction.Up => (i, line),
                Game2048Direction.Down => (Size - 1 - i, line),
                _ => (line, i),
            };
        }
        return coords;
    }

    /// <summary>处理一条线；返回是否有位置变化。</summary>
    private bool ProcessLine(
        (int Row, int Column)[] coordinates,
        Game2048MergeRule mergeRule,
        HashSet<int> mergedPositions)
    {
        var original = new int[Size];
        var compressed = new List<int>(Size);
        for (var i = 0; i < Size; i++)
        {
            original[i] = _cells[coordinates[i].Row, coordinates[i].Column];
            if (original[i] != 0) compressed.Add(original[i]);
        }

        if (compressed.Count == 0) return false;

        var merged = MergeOnce(compressed);
        var lastMerged = merged.MergedPositions;
        Score += merged.ScoreGained;
        MergeCount += merged.MergedPositions.Count;

        if (mergeRule == Game2048MergeRule.Chain)
        {
            // 连锁：合成出的 4、8……本轮继续向目标边找同值方块。
            while (true)
            {
                var next = MergeOnce(merged.Values);
                if (next.MergedPositions.Count == 0) break;
                Score += next.ScoreGained;
                MergeCount += next.MergedPositions.Count;
                merged = next;
                lastMerged = next.MergedPositions;
            }
        }

        var changed = false;
        for (var i = 0; i < Size; i++)
        {
            var value = i < merged.Values.Count ? merged.Values[i] : 0;
            if (original[i] != value) changed = true;
            _cells[coordinates[i].Row, coordinates[i].Column] = value;
        }

        if (lastMerged.Count > 0)
        {
            foreach (var position in lastMerged)
            {
                if (position >= 0 && position < Size)
                {
                    var coordinate = coordinates[position];
                    mergedPositions.Add(coordinate.Row * Size + coordinate.Column);
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// 对已经压缩过的一条线做一次“相邻同值配对”。返回的 Values 已经再次压缩；
    /// ScoreGained / MergedPositions 只反映本次配对。
    /// </summary>
    private static (List<int> Values, int ScoreGained, List<int> MergedPositions) MergeOnce(List<int> values)
    {
        var result = new List<int>(values.Count);
        var mergedPositions = new List<int>();
        var score = 0;

        for (var i = 0; i < values.Count; i++)
        {
            if (i + 1 < values.Count && values[i] == values[i + 1])
            {
                var mergedValue = values[i] * 2;
                result.Add(mergedValue);
                mergedPositions.Add(result.Count - 1);
                score += mergedValue;
                i++;
            }
            else
            {
                result.Add(values[i]);
            }
        }

        return (result, score, mergedPositions);
    }
}
