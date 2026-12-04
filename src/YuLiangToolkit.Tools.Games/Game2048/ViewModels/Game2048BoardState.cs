namespace YuLiangToolkit.Tools.Games.Game2048.ViewModels;

/// <summary>
/// 2048 棋盘渲染快照：自绘控件只认这一份不可变数据，不回读引擎。
/// </summary>
public sealed class Game2048BoardViewState
{
    /// <summary>16 格数字（行优先，0 = 空格）。</summary>
    public IReadOnlyList<int> Cells { get; init; } = Array.Empty<int>();

    /// <summary>当前被道具选中的格子。</summary>
    public IReadOnlySet<int> SelectedCells { get; init; } = new HashSet<int>();

    /// <summary>刚发生合成的格子（做一下放大动画）。</summary>
    public IReadOnlySet<int> MergedCells { get; init; } = new HashSet<int>();

    /// <summary>刚生成的新数字格子（做一下弹入动画）。</summary>
    public IReadOnlySet<int> NewCells { get; init; } = new HashSet<int>();

    /// <summary>空状态。</summary>
    public static Game2048BoardViewState Empty { get; } = new()
    {
        Cells = new int[Game2048Engine.CellCount],
    };

    /// <summary>取某格（越界 / 数据不完整返回 0）。</summary>
    public int CellAt(int index)
        => index >= 0 && index < Cells.Count ? Cells[index] : 0;
}
