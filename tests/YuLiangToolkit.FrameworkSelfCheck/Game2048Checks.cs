using YuLiangToolkit.App.Models;
using YuLiangToolkit.Core.Tools;
using YuLiangToolkit.Tools.Games.Game2048;
using YuLiangToolkit.Tools.Games.Game2048.ViewModels;
using YuLiangToolkit.Tools.Games.Snake;
using YuLiangToolkit.Tools.Games.Tetris;

namespace YuLiangToolkit.FrameworkSelfCheck;

/// <summary>
/// 「游戏 → 2048」自检：工具与类别注册、4×4 初始棋盘、四个方向移动、
/// 单步 / 连锁合并（含用户重点关心的四个 2 示例）、计分、随机出块、胜负判断、
/// 六种道具效果、回退快照、配置与背包规则。
///
/// <para>全部纯逻辑：不创建窗口、不渲染、不碰真实 Data / Config。</para>
/// </summary>
internal static class Game2048Checks
{
    private delegate void CheckFn(string name, bool ok, string detail = "");

    public static void Run(Action<string, bool, string> check, Action<string, bool> report)
    {
        _ = report;
        CheckFn fn = (name, ok, detail) => check(name, ok, detail);

        CheckMetadata(fn);
        CheckCategory(fn);
        CheckInitialBoard(fn);
        CheckMergeRules(fn);
        CheckDirections(fn);
        CheckNoMoveAndSpawn(fn);
        CheckWinAndGameOver(fn);
        CheckBomb(fn);
        CheckSwap(fn);
        CheckDouble(fn);
        CheckRemoteMerge(fn);
        CheckShuffle(fn);
        CheckSnapshot(fn);
        CheckInventory(fn);
        CheckConfig(fn);
        CheckViewModel(fn);
    }

    // ---------------------------------------------------------------- 元数据

    private static void CheckMetadata(CheckFn check)
    {
        var tool = new Game2048Tool();

        check("[2048] 工具 Id 是 game-2048", tool.Id == "game-2048", tool.Id);
        check("[2048] 工具名是「2048」", tool.Name == "2048", tool.Name);
        check("[2048] 图标是 🔢", tool.EmojiIcon == "🔢", tool.EmojiIcon);
        check("[2048] 分类与类别路径都是「游戏」",
            tool.Category == "游戏" && tool.CategoryPath.SequenceEqual(new[] { "游戏" }),
            $"{tool.Category} / {string.Join("/", tool.CategoryPath)}");
        check("[2048] Order = 71（游戏类别第二块）", tool.Order == 71, tool.Order.ToString());
        check("[2048] 标签能搜到 2048 / 数字 / 小游戏 / 道具",
            tool.Tags.Contains("2048") && tool.Tags.Contains("数字")
            && tool.Tags.Contains("小游戏") && tool.Tags.Contains("道具"),
            string.Join(",", tool.Tags));
        check("[2048] 描述提到单步 / 连锁 / 炸弹 / 回退",
            tool.Description.Contains("单步") && tool.Description.Contains("连锁")
            && tool.Description.Contains("炸弹") && tool.Description.Contains("回退"),
            tool.Description);
        check("[2048] 工具 Id 与 Game2048Config.ToolId 一致",
            tool.Id == Game2048Config.ToolId, Game2048Config.ToolId);
        check("[2048] 实现了 ITool 接口", tool is ITool);
    }

    private static void CheckCategory(CheckFn check)
    {
        check("[2048] ShellCategories.Games = 游戏", ShellCategories.Games == "游戏", ShellCategories.Games);

        ITool[] tools = { new SnakeTool(), new Game2048Tool(), new TetrisTool() };
        var root = ToolCatalog.Build(tools, ShellCategories.All);
        var games = root.FindByPath(new[] { "游戏" });

        check("[2048] 目录树里有「游戏」节点", games is not null,
            string.Join(" / ", root.Children.Select(c => c.Name)));
        if (games is not null)
        {
            check("[2048] 「游戏」节点按 Order 排成 俄罗斯方块 → 2048 → 贪吃蛇",
                games.Tools.Select(t => t.Id).SequenceEqual(new[] { "tetris", "game-2048", "snake" }),
                string.Join(",", games.Tools.Select(t => t.Id)));
            check("[2048] 游戏节点递归计数 = 3", games.ToolCount == 3, games.ToolCount.ToString());
        }

        var category = ShellCategories.All.FirstOrDefault(c => c.Path.SequenceEqual(new[] { "游戏" }));
        check("[2048] 游戏分类描述里加了 2048",
            category is not null && category.Description.Contains("2048"),
            category?.Description ?? "没有游戏分类");
    }

    // ---------------------------------------------------------------- 初始棋盘

    private static void CheckInitialBoard(CheckFn check)
    {
        var engine = new Game2048Engine(new Random(20261204));
        var cells = engine.ToArray();

        check("[2048] 新局棋盘是 16 格", cells.Length == Game2048Engine.CellCount, cells.Length.ToString());
        check("[2048] 新局恰好两个数字", cells.Count(v => v > 0) == 2,
            string.Join(",", cells));
        check("[2048] 初始数字只有 2 / 4",
            cells.Where(v => v > 0).All(v => v is 2 or 4),
            string.Join(",", cells.Where(v => v > 0)));
        check("[2048] 初始分数 / 步数 / 合成次数都是 0",
            engine.Score == 0 && engine.Moves == 0 && engine.MergeCount == 0,
            $"{engine.Score}/{engine.Moves}/{engine.MergeCount}");
        check("[2048] 初始不是游戏结束", !engine.IsGameOver && engine.HasAvailableMove());
        check("[2048] 越界读格返回 0",
            engine.CellAt(-1) == 0 && engine.CellAt(16) == 0 && engine.CellAt(9, 9) == 0);
    }

    // ---------------------------------------------------------------- 合并规则（重点）

    private static void CheckMergeRules(CheckFn check)
    {
        var standard = Board(2, 2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var standardResult = standard.Move(Game2048Direction.Right, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 单步：一行四个 2 往右 → 两个 4（不是 8）",
            Row(standard, 0).SequenceEqual(new[] { 0, 0, 4, 4 }),
            string.Join(",", Row(standard, 0)));
        check("[2048] 单步：四个 2 本步得分 = 4 + 4 = 8",
            standard.Score == 8 && standardResult.ScoreGained == 8,
            $"{standard.Score}/{standardResult.ScoreGained}");

        var second = standard.Move(Game2048Direction.Right, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 单步：再按一次右 → 一个 8",
            Row(standard, 0).SequenceEqual(new[] { 0, 0, 0, 8 }),
            string.Join(",", Row(standard, 0)));
        check("[2048] 单步：第二次得分 +8（累计 16）",
            second.Moved && standard.Score == 16,
            $"{standard.Score}/{second.ScoreGained}");

        var chain = Board(2, 2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var chainResult = chain.Move(Game2048Direction.Right, Game2048MergeRule.Chain, spawnTile: false);
        check("[2048] 连锁：一行四个 2 往右 → 本轮直接一个 8",
            Row(chain, 0).SequenceEqual(new[] { 0, 0, 0, 8 }),
            string.Join(",", Row(chain, 0)));
        check("[2048] 连锁：本步得分 4 + 4 + 8 = 16",
            chain.Score == 16 && chainResult.ScoreGained == 16,
            $"{chain.Score}/{chainResult.ScoreGained}");
        check("[2048] 连锁：本步合成 3 次",
            chain.MergeCount == 3 && chainResult.MergedTileCount == 3,
            $"{chain.MergeCount}/{chainResult.MergedTileCount}");

        var oneMerge = Board(2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        oneMerge.Move(Game2048Direction.Left, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 单步：2,2,2 往左 → 4,2（每个块一轮只合一次）",
            Row(oneMerge, 0).SequenceEqual(new[] { 4, 2, 0, 0 }),
            string.Join(",", Row(oneMerge, 0)));

        var chainMixed = Board(2, 2, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        chainMixed.Move(Game2048Direction.Left, Game2048MergeRule.Chain, spawnTile: false);
        check("[2048] 连锁：2,2,4 往左 → 本轮直接 8",
            Row(chainMixed, 0).SequenceEqual(new[] { 8, 0, 0, 0 }),
            string.Join(",", Row(chainMixed, 0)));
        check("[2048] 连锁：2,2,4 的分数 = 4 + 8 = 12",
            chainMixed.Score == 12, chainMixed.Score.ToString());
    }

    // ---------------------------------------------------------------- 四个方向

    private static void CheckDirections(CheckFn check)
    {
        var left = Board(0, 2, 0, 2, 4, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        left.Move(Game2048Direction.Left, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 左移能跨空格合并",
            Row(left, 0).SequenceEqual(new[] { 4, 0, 0, 0 })
            && Row(left, 1).SequenceEqual(new[] { 8, 0, 0, 0 }),
            $"{string.Join(",", Row(left, 0))} / {string.Join(",", Row(left, 1))}");

        var right = Board(2, 0, 2, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        right.Move(Game2048Direction.Right, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 右移：2,0,2,4 → 0,0,4,4（靠右合并）",
            Row(right, 0).SequenceEqual(new[] { 0, 0, 4, 4 }),
            string.Join(",", Row(right, 0)));

        var up = Board(
            2, 0, 0, 0,
            2, 0, 0, 0,
            2, 0, 0, 0,
            2, 0, 0, 0);
        up.Move(Game2048Direction.Up, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 上移：一列四个 2 → 4,4,0,0",
            Column(up, 0).SequenceEqual(new[] { 4, 4, 0, 0 }),
            string.Join(",", Column(up, 0)));

        var down = Board(
            2, 0, 0, 0,
            2, 0, 0, 0,
            2, 0, 0, 0,
            2, 0, 0, 0);
        down.Move(Game2048Direction.Down, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 下移：一列四个 2 → 0,0,4,4",
            Column(down, 0).SequenceEqual(new[] { 0, 0, 4, 4 }),
            string.Join(",", Column(down, 0)));

        var verticalChain = Board(
            2, 0, 0, 0,
            2, 0, 0, 0,
            2, 0, 0, 0,
            2, 0, 0, 0);
        verticalChain.Move(Game2048Direction.Down, Game2048MergeRule.Chain, spawnTile: false);
        check("[2048] 连锁下移：一列四个 2 → 0,0,0,8",
            Column(verticalChain, 0).SequenceEqual(new[] { 0, 0, 0, 8 }),
            string.Join(",", Column(verticalChain, 0)));
    }

    // ---------------------------------------------------------------- 无移动 / 随机出块

    private static void CheckNoMoveAndSpawn(CheckFn check)
    {
        var stuck = Board(
            2, 4, 8, 16,
            4, 8, 16, 32,
            8, 16, 32, 64,
            16, 32, 64, 128);
        var result = stuck.Move(Game2048Direction.Left, Game2048MergeRule.Standard);
        check("[2048] 每行都不同且没有空格时左移无效",
            !result.Moved && stuck.Moves == 0 && stuck.Score == 0,
            $"{result.Moved}/{stuck.Moves}/{stuck.Score}");

        var spawn = Board(2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var spawnResult = spawn.Move(Game2048Direction.Left, Game2048MergeRule.Standard);
        check("[2048] 有效移动后会在空格生成一个新数字",
            spawnResult.Moved && spawnResult.SpawnedIndex >= 0
            && spawn.ToArray().Count(v => v > 0) == 2
            && spawn.ToArray()[spawnResult.SpawnedIndex] is 2 or 4,
            $"spawn={spawnResult.SpawnedIndex} cells={string.Join(",", spawn.ToArray())}");

        var fullMerge = Board(
            2, 2, 4, 8,
            4, 8, 16, 32,
            8, 16, 32, 64,
            16, 32, 64, 128);
        var fullResult = fullMerge.Move(Game2048Direction.Left, Game2048MergeRule.Standard);
        check("[2048] 满盘但能合并时仍可移动并出块",
            fullResult.Moved && fullResult.SpawnedIndex >= 0,
            $"{fullResult.Moved}/{fullResult.SpawnedIndex}");
    }

    // ---------------------------------------------------------------- 胜利 / 失败

    private static void CheckWinAndGameOver(CheckFn check)
    {
        var win = Board(1024, 1024, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var result = win.Move(Game2048Direction.Left, Game2048MergeRule.Standard, spawnTile: false);
        check("[2048] 两个 1024 合成 2048 → HasWon",
            result.ReachedTarget && win.HasWon && win.MaxTile == 2048,
            $"won={win.HasWon} max={win.MaxTile}");

        var dead = Board(
            2, 4, 2, 4,
            4, 2, 4, 2,
            2, 4, 2, 4,
            4, 2, 4, 2);
        check("[2048] 满盘且上下左右都没有相同数字 → 游戏结束",
            dead.IsGameOver && !dead.HasAvailableMove(), dead.IsGameOver.ToString());

        var alive = Board(
            2, 2, 4, 8,
            4, 8, 16, 32,
            8, 16, 32, 64,
            16, 32, 64, 128);
        check("[2048] 满盘但有相邻相同数字 → 还能走",
            !alive.IsGameOver && alive.HasAvailableMove(), alive.IsGameOver.ToString());
    }

    // ---------------------------------------------------------------- 道具

    private static void CheckBomb(CheckFn check)
    {
        var engine = Board(2, 4, 8, 16, 32, 64, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check("[2048] 炸弹：炸掉指定非空格返回 true", engine.BombAt(5) && engine.CellAt(5) == 0,
            engine.CellAt(5).ToString());
        check("[2048] 炸弹：炸空格返回 false", !engine.BombAt(6));
        check("[2048] 炸弹：炸完棋盘仍可继续", !engine.IsGameOver);
    }

    private static void CheckSwap(CheckFn check)
    {
        var engine = Board(2, 4, 8, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check("[2048] 交换：两个非空格互换",
            engine.SwapCells(0, 1) && engine.CellAt(0) == 4 && engine.CellAt(1) == 2,
            $"{engine.CellAt(0)},{engine.CellAt(1)}");
        check("[2048] 交换：不允许换到空格", !engine.SwapCells(0, 4));
        check("[2048] 交换：同一个格子不处理", !engine.SwapCells(0, 0));
    }

    private static void CheckDouble(CheckFn check)
    {
        var engine = Board(16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check("[2048] 倍增：16 → 32", engine.DoubleAt(0) && engine.CellAt(0) == 32,
            engine.CellAt(0).ToString());
        check("[2048] 倍增：按新数字加分（+32）", engine.Score == 32, engine.Score.ToString());
        check("[2048] 倍增：空格返回 false", !engine.DoubleAt(1));

        var win = Board(1024, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check("[2048] 倍增：1024 → 2048 也算达成目标",
            win.DoubleAt(0) && win.HasWon && win.CellAt(0) == 2048,
            $"won={win.HasWon} value={win.CellAt(0)}");
    }

    private static void CheckRemoteMerge(CheckFn check)
    {
        var engine = Board(4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4);
        check("[2048] 遥控合并：两个相同数字隔空合成",
            engine.RemoteMerge(0, 15) && engine.CellAt(0) == 8 && engine.CellAt(15) == 0,
            $"{engine.CellAt(0)}/{engine.CellAt(15)}");
        check("[2048] 遥控合并：得分 +8、合成次数 +1",
            engine.Score == 8 && engine.MergeCount == 1,
            $"{engine.Score}/{engine.MergeCount}");

        var unequal = Board(2, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check("[2048] 遥控合并：数字不同不能合", !unequal.RemoteMerge(0, 1));
    }

    private static void CheckShuffle(CheckFn check)
    {
        var engine = Board(2, 4, 8, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var before = engine.ToArray().Where(v => v > 0).OrderBy(v => v).ToArray();
        var occupiedBefore = engine.ToArray().Count(v => v > 0);
        var shuffled = engine.ShuffleCells();
        var after = engine.ToArray().Where(v => v > 0).OrderBy(v => v).ToArray();
        check("[2048] 洗牌：数字集合不变、占格数不变",
            shuffled && before.SequenceEqual(after) && engine.ToArray().Count(v => v > 0) == occupiedBefore,
            $"{string.Join(",", before)} / {string.Join(",", after)}");

        var one = Board(2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        check("[2048] 洗牌：不足两个数字不处理", !one.ShuffleCells());
    }

    private static void CheckSnapshot(CheckFn check)
    {
        var engine = Board(2, 2, 4, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        engine.Move(Game2048Direction.Left, Game2048MergeRule.Standard, spawnTile: false);
        var snapshot = engine.CaptureState();
        engine.Move(Game2048Direction.Left, Game2048MergeRule.Standard, spawnTile: false);
        engine.RestoreState(snapshot);

        check("[2048] 回退快照：棋盘 / 分数 / 步数 / 合成次数完整还原",
            engine.ToArray().SequenceEqual(new[] { 4, 4, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })
            && engine.Score == 4 && engine.Moves == 1 && engine.MergeCount == 1,
            $"{string.Join(",", engine.ToArray())} / {engine.Score}/{engine.Moves}/{engine.MergeCount}");
    }

    // ---------------------------------------------------------------- 背包 / 配置

    private static void CheckInventory(CheckFn check)
    {
        var inventory = new Game2048Inventory();
        inventory.Reset();
        check("[2048] 背包初始 9 个道具",
            inventory.Total == 9
            && inventory.CountOf(Game2048ItemKind.Bomb) == 2
            && inventory.CountOf(Game2048ItemKind.Swap) == 2
            && inventory.CountOf(Game2048ItemKind.Double) == 1
            && inventory.CountOf(Game2048ItemKind.RemoteMerge) == 1
            && inventory.CountOf(Game2048ItemKind.Shuffle) == 1
            && inventory.CountOf(Game2048ItemKind.Undo) == 2,
            inventory.Total.ToString());

        check("[2048] 背包：消耗后数量 -1",
            inventory.Use(Game2048ItemKind.Bomb) && inventory.CountOf(Game2048ItemKind.Bomb) == 1);
        inventory.Add(Game2048ItemKind.Bomb, 99);
        check("[2048] 背包：单个道具上限 9",
            inventory.CountOf(Game2048ItemKind.Bomb) == Game2048Inventory.MaxPerItem,
            inventory.CountOf(Game2048ItemKind.Bomb).ToString());
        check("[2048] 背包：没有道具时 Use 返回 false",
            !new Game2048Inventory().Use(Game2048ItemKind.Bomb));

        var snapshot = inventory.Capture();
        inventory.Use(Game2048ItemKind.Bomb);
        inventory.Restore(snapshot);
        check("[2048] 背包：快照恢复数量", inventory.CountOf(Game2048ItemKind.Bomb) == 9,
            inventory.CountOf(Game2048ItemKind.Bomb).ToString());

        check("[2048] 道具目录共 6 种且顺序固定",
            Game2048Items.All.Count == 6
            && Game2048Items.All.Select(i => i.Kind).SequenceEqual(new[]
            {
                Game2048ItemKind.Bomb, Game2048ItemKind.Swap, Game2048ItemKind.Double,
                Game2048ItemKind.RemoteMerge, Game2048ItemKind.Shuffle, Game2048ItemKind.Undo,
            }),
            string.Join(",", Game2048Items.All.Select(i => i.Name)));
        check("[2048] 道具说明和数字键 1–6 齐全",
            Game2048Items.All.Select(i => i.Description).All(d => d.Length > 10)
            && Game2048Items.All.Select(i => i.Shortcut).SequenceEqual(new[] { "1", "2", "3", "4", "5", "6" }));
    }

    private static void CheckConfig(CheckFn check)
    {
        var cfg = new Game2048Config();
        check("[2048] 配置默认：传统模式 / 单步合并 / 最高分 0",
            cfg.ModeValue == Game2048Mode.Classic
            && cfg.MergeRuleValue == Game2048MergeRule.Standard
            && cfg.ClassicBest == 0 && cfg.ItemsBest == 0,
            $"{cfg.Mode}/{cfg.MergeRule}/{cfg.ClassicBest}/{cfg.ItemsBest}");

        cfg.Mode = "ITEMS";
        cfg.MergeRule = "CHAIN";
        check("[2048] 配置：模式 / 合并规则大小写归一",
            cfg.Mode == "items" && cfg.MergeRule == "chain",
            $"{cfg.Mode}/{cfg.MergeRule}");

        check("[2048] 配置：两种模式最高分互不影响",
            cfg.SubmitHighScore(Game2048Mode.Classic, 1200)
            && cfg.ClassicBest == 1200 && cfg.ItemsBest == 0
            && cfg.SubmitHighScore(Game2048Mode.Items, 800)
            && cfg.ItemsBest == 800,
            $"{cfg.ClassicBest}/{cfg.ItemsBest}");
        check("[2048] 配置：低分不会覆盖纪录",
            !cfg.SubmitHighScore(Game2048Mode.Classic, 100) && cfg.ClassicBest == 1200,
            cfg.ClassicBest.ToString());
        check("[2048] 配置：非法模式值回落传统、非法规则回落单步",
            new Game2048Config { Mode = "bad", MergeRule = "bad" }.ModeValue == Game2048Mode.Classic
            && new Game2048Config { Mode = "bad", MergeRule = "bad" }.MergeRuleValue == Game2048MergeRule.Standard);
    }

    // ---------------------------------------------------------------- VM 链路

    private static void CheckViewModel(CheckFn check)
    {
        using var vm = new Game2048ViewModel();

        check("[2048] VM：默认传统模式，道具栏共 6 格",
            vm.Mode == Game2048Mode.Classic && vm.ItemSlots.Count == 6,
            $"{vm.Mode}/{vm.ItemSlots.Count}");

        vm.ItemsModeIsChecked = true;
        check("[2048] VM：切道具模式新开一局并恢复 9 个道具",
            vm.IsItemsMode && vm.ItemSlots.Sum(s => s.Count) == 9
            && vm.ItemSlots.All(s => s.IsAvailable),
            $"{vm.IsItemsMode}/{vm.ItemSlots.Sum(s => s.Count)}");

        var occupied = Enumerable.Range(0, Game2048Engine.CellCount)
            .FirstOrDefault(index => vm.BoardState.CellAt(index) > 0);
        var valueBefore = vm.BoardState.CellAt(occupied);
        vm.SelectItem(vm.ItemSlots[0]);   // 炸弹
        check("[2048] VM：选道具后进入瞄准态并高亮卡片",
            vm.ItemSlots[0].IsSelected && vm.ItemHintText.Contains("炸弹"),
            vm.ItemHintText);

        vm.CellClicked(occupied);
        check("[2048] VM：点格子使用炸弹，格子变空、数量 -1",
            vm.BoardState.CellAt(occupied) == 0 && vm.ItemSlots[0].Count == 1,
            $"value={vm.BoardState.CellAt(occupied)} count={vm.ItemSlots[0].Count}");

        check("[2048] VM：用道具后可以回退", vm.CanUndo);
        vm.UndoItemCommand.Execute(null);
        check("[2048] VM：回退恢复被炸掉的数字和炸弹数量，回退 -1",
            vm.BoardState.CellAt(occupied) == valueBefore
            && vm.ItemSlots[0].Count == 2
            && vm.ItemSlots[5].Count == 1,
            $"value={vm.BoardState.CellAt(occupied)} bomb={vm.ItemSlots[0].Count} undo={vm.ItemSlots[5].Count}");

        vm.ChainMergeIsChecked = true;
        check("[2048] VM：合并规则单选切换会同步配置与提示",
            vm.Cfg.MergeRuleValue == Game2048MergeRule.Chain
            && vm.MergeRuleBadge == "连锁合并"
            && vm.MergeRuleHint.Contains("直接变成一个 8"),
            $"{vm.Cfg.MergeRule}/{vm.MergeRuleBadge}");

        vm.ClassicModeIsChecked = true;
        check("[2048] VM：切回传统模式会重开且道具全部禁用",
            vm.Mode == Game2048Mode.Classic && vm.ItemSlots.All(s => !s.IsAvailable),
            $"{vm.Mode}/{vm.ItemSlots.Count(s => s.IsAvailable)}");
    }

    // ---------------------------------------------------------------- 工具函数

    private static Game2048Engine Board(params int[] values)
    {
        var engine = new Game2048Engine(new Random(12345));
        engine.LoadBoard(values);
        return engine;
    }

    private static int[] Row(Game2048Engine engine, int row)
        => Enumerable.Range(0, Game2048Engine.Size).Select(c => engine.CellAt(row, c)).ToArray();

    private static int[] Column(Game2048Engine engine, int column)
        => Enumerable.Range(0, Game2048Engine.Size).Select(r => engine.CellAt(r, column)).ToArray();
}
