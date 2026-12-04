using System.Windows;
using YuLiangToolkit.Core.Tools;
using YuLiangToolkit.Tools.Games.Game2048.ViewModels;
using YuLiangToolkit.Tools.Games.Game2048.Views;

namespace YuLiangToolkit.Tools.Games.Game2048;

/// <summary>
/// 「2048」功能入口：4×4 数字合成，合并规则可选单步 / 连锁；
/// 传统模式纯经典玩法，道具模式带炸弹、交换、倍增、遥控合并、洗牌与回退。
/// </summary>
public sealed class Game2048Tool : ITool
{
    /// <inheritdoc />
    public string Id => Game2048Config.ToolId;

    /// <inheritdoc />
    public string Name => "2048";

    /// <inheritdoc />
    public string Description
        => "4×4 数字合成：方向键 / WASD 移动，相同数字相加，目标 2048；"
        + "合并规则可切换「单步（四个 2 先合两个 4）」或「连锁（一步直接合到 8）」；"
        + "传统模式 / 道具模式，道具含炸弹、交换、倍增、遥控合并、洗牌、回退，积分还能换随机道具。";

    /// <inheritdoc />
    public string EmojiIcon => "🔢";

    /// <inheritdoc />
    public string Category => "游戏";

    /// <inheritdoc />
    public IReadOnlyList<string> CategoryPath => new[] { "游戏" };

    /// <inheritdoc />
    public IReadOnlyList<string> Tags => new[]
    {
        "2048", "数字", "合成", "小游戏", "游戏", "益智", "单机", "道具",
    };

    /// <summary>「游戏」类别里的第二块（俄罗斯方块 70、2048 71、贪吃蛇 72）。</summary>
    public int Order => 71;

    /// <inheritdoc />
    public FrameworkElement CreateView()
        => new Game2048View { DataContext = new Game2048ViewModel() };
}
