using System.ComponentModel;
using System.Runtime.CompilerServices;
using YuLiangToolkit.Core.Storage;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Models;

/// <summary>
/// 磁盘树里的一个节点（一个文件夹或一个文件）。
///
/// <para><b>为什么不用 ObservableObject</b>：一次全盘扫描轻松几十万节点，
/// 每个都挂 <see cref="INotifyPropertyChanged"/> 事件 + 字段冗余会白吃几十 MB；
/// 节点在扫描结束时就定稿（父子关系、大小、数量都不再变），只有「占比」需要在换算时算，
/// 所以这里用普通类 + 手动算属性，靠界面模板按需读取。</para>
/// </summary>
public sealed class DiskNode
{
    private List<DiskNode>? _children;

    /// <summary>构造一个节点。</summary>
    /// <param name="name">显示名（文件名 / 文件夹名，盘符根用「C:\」这种形式）。</param>
    /// <param name="fullPath">完整路径。</param>
    /// <param name="isDirectory">是不是文件夹。</param>
    /// <param name="depth">相对扫描根的层级（根 = 0）。</param>
    public DiskNode(string name, string fullPath, bool isDirectory, int depth)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        Depth = depth;
    }

    /// <summary>显示名。</summary>
    public string Name { get; }

    /// <summary>完整路径。</summary>
    public string FullPath { get; }

    /// <summary>是不是文件夹。</summary>
    public bool IsDirectory { get; }

    /// <summary>相对扫描根的层级（根 = 0）。</summary>
    public int Depth { get; }

    /// <summary>父节点（根为 null）。</summary>
    public DiskNode? Parent { get; internal set; }

    /// <summary>递归大小（字节）。文件就是自身大小。</summary>
    public long SizeBytes { get; internal set; }

    /// <summary>递归文件数（文件夹 = 子树的文件总数）。</summary>
    public int FileCount { get; internal set; }

    /// <summary>递归文件夹数（不含自己）。</summary>
    public int FolderCount { get; internal set; }

    /// <summary>最后修改时间（文件取自身，文件夹取子树里最新的那个）。</summary>
    public DateTime LastWriteTime { get; internal set; }

    /// <summary>扩展名（小写含点；文件夹为空串）。</summary>
    public string Extension => IsDirectory ? "" : Path.GetExtension(Name).ToLowerInvariant();

    /// <summary>已定稿的子节点（按需创建；文件节点为 null）。</summary>
    public List<DiskNode>? Children
    {
        get => _children;
        set => _children = value;
    }

    /// <summary>直接子节点数量（未展开 / 文件为 0）。</summary>
    public int ChildCount => _children?.Count ?? 0;

    /// <summary>是否有子节点（WPF 树里决定要不要显示展开箭头）。</summary>
    public bool HasChildren => ChildCount > 0;

    /// <summary>大小文案（1.5 GB 这种）。</summary>
    public string SizeText => FileSize.Format(SizeBytes);

    /// <summary>内容描述：文件夹显示「N 个文件 · M 个文件夹」。</summary>
    public string CountText => IsDirectory
        ? $"{FileCount:N0} 个文件 · {FolderCount:N0} 个文件夹"
        : "";

    /// <summary>最后修改时间文案。</summary>
    public string ModifiedText => LastWriteTime == default ? "—" : LastWriteTime.ToString("yyyy-MM-dd HH:mm");

    /// <summary>图标（文件夹 / 文件两种）。</summary>
    public string Icon => IsDirectory ? "📁" : "📄";

    /// <summary>子节点按大小从大到小排好（扫描结束时调用一次）。</summary>
    public void SortChildrenDescending()
    {
        _children?.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
    }

    /// <summary>把子节点大小加到自己身上（扫描聚合用）。</summary>
    internal void Accumulate(long size, int files, int folders, DateTime lastWrite)
    {
        SizeBytes += size;
        FileCount += files;
        FolderCount += folders;
        if (lastWrite > LastWriteTime) LastWriteTime = lastWrite;
    }

    public override string ToString() => $"{Name} ({SizeText})";
}

/// <summary>
/// 目录树里用于界面绑定的「一层子项」包装：带上「占父节点百分比」与占比条长度。
/// 树 / 子项列表都用它，切换节点时重新生成（只生成当前可见的一层，不给整棵树套包装）。
/// </summary>
public sealed class DiskEntry : INotifyPropertyChanged, IDiskRow
{
    private double _ratio;

    /// <summary>包装一个节点（ratio = 该节点大小 ÷ 参照节点大小）。</summary>
    public DiskEntry(DiskNode node, long referenceBytes)
    {
        Node = node;
        SetReference(referenceBytes);
    }

    /// <summary>右键菜单 / 行按钮用的动作集合（共享实例）。</summary>
    public DiskRowActions Actions => DiskRowActions.Instance;

    /// <summary>被包装的节点。</summary>
    public DiskNode Node { get; }

    /// <summary>名称。</summary>
    public string Name => Node.Name;

    /// <summary>完整路径（提示文字 / 右键用）。</summary>
    public string FullPath => Node.FullPath;

    /// <summary>是否是文件夹。</summary>
    public bool IsDirectory => Node.IsDirectory;

    /// <summary>大小。</summary>
    public long SizeBytes => Node.SizeBytes;

    /// <summary>大小文案。</summary>
    public string SizeText => Node.SizeText;

    /// <summary>文件 / 文件夹数量文案。</summary>
    public string CountText => Node.CountText;

    /// <summary>修改时间文案。</summary>
    public string ModifiedText => Node.ModifiedText;

    /// <summary>图标。</summary>
    public string Icon => Node.Icon;

    /// <summary>占参照节点（通常是父节点）的百分比 0 ~ 100。</summary>
    public double Ratio
    {
        get => _ratio;
        private set
        {
            _ratio = value;
            OnPropertyChanged(nameof(Ratio));
            OnPropertyChanged(nameof(RatioText));
        }
    }

    /// <summary>百分比文案（例如 21.8%）。</summary>
    public string RatioText => _ratio <= 0 ? "—" : $"{_ratio:0.0}%";

    /// <summary>换一个参照大小（父节点大小变了 / 换节点时重算）。</summary>
    public void SetReference(long referenceBytes)
        => Ratio = referenceBytes <= 0 ? 0 : Math.Clamp((double)SizeBytes * 100.0 / referenceBytes, 0, 100);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public override string ToString() => $"{Name} ({SizeText}, {RatioText})";
}
