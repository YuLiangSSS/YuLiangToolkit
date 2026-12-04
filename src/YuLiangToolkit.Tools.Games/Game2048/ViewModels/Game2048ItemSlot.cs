using YuLiangToolkit.Core.Mvvm;

namespace YuLiangToolkit.Tools.Games.Game2048.ViewModels;

/// <summary>道具栏里的一格：数量、是否选中、是否可用都从这里通知界面。</summary>
public sealed class Game2048ItemSlot : ObservableObject
{
    private int _count;
    private bool _isSelected;
    private bool _isAvailable;

    /// <summary>按静态定义创建。</summary>
    public Game2048ItemSlot(Game2048ItemDefinition definition)
    {
        Definition = definition;
    }

    /// <summary>静态定义。</summary>
    public Game2048ItemDefinition Definition { get; }

    /// <summary>道具种类。</summary>
    public Game2048ItemKind Kind => Definition.Kind;

    /// <summary>显示名。</summary>
    public string Name => Definition.Name;

    /// <summary>图标。</summary>
    public string Glyph => Definition.Glyph;

    /// <summary>数字键。</summary>
    public string Shortcut => Definition.Shortcut;

    /// <summary>需要点几个格子（0 = 立即生效）。</summary>
    public int TargetCount => Definition.TargetCount;

    /// <summary>说明。</summary>
    public string Description => Definition.Description;

    /// <summary>剩余数量。</summary>
    public int Count
    {
        get => _count;
        private set
        {
            if (!Set(ref _count, value)) return;
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>数量文本（×2）。</summary>
    public string CountText => $"×{Count}";

    /// <summary>是不是已经用完了。</summary>
    public bool IsEmpty => Count <= 0;

    /// <summary>已选中（准备点目标格子）。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        private set => Set(ref _isSelected, value);
    }

    /// <summary>当前是否允许点击（模式 / 遮罩 / 数量都会影响）。</summary>
    public bool IsAvailable
    {
        get => _isAvailable;
        private set => Set(ref _isAvailable, value);
    }

    /// <summary>按钮上的键位提示。</summary>
    public string ShortcutText => $"数字键 {Shortcut}";

    /// <summary>悬停说明。</summary>
    public string ToolTipText => $"{Glyph} {Name}（数字键 {Shortcut}）\n{Description}\n剩余 {Count} 个";

    /// <summary>刷新数量。</summary>
    public void SetCount(int count)
    {
        Count = Math.Clamp(count, 0, Game2048Inventory.MaxPerItem);
        OnPropertyChanged(nameof(ToolTipText));
    }

    /// <summary>刷新选中状态。</summary>
    public void SetSelected(bool selected) => IsSelected = selected;

    /// <summary>刷新是否允许点击。</summary>
    public void SetAvailable(bool available) => IsAvailable = available;
}
