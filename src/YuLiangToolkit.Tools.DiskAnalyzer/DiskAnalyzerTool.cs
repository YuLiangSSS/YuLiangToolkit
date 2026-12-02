using System.Windows;
using YuLiangToolkit.Core.Tools;
using YuLiangToolkit.Tools.DiskAnalyzer.ViewModels;
using YuLiangToolkit.Tools.DiskAnalyzer.Views;

namespace YuLiangToolkit.Tools.DiskAnalyzer;

/// <summary>
/// 「磁盘分析器」工具入口：磁盘空间树 / 饼图 / 矩形树图 + 文件类型统计、大文件、临时文件、重复文件，
/// 并把原来的「AppData 清理」收进本工具的第二个页签（原工具入口保留可用）。
/// </summary>
public sealed class DiskAnalyzerTool : ITool
{
    public string Id => DiskAnalyzerConfig.ToolId;

    public string Name => "磁盘分析器";

    public string Description =>
        "扫描任意磁盘 / 文件夹，用大小树、饼图和矩形树图看清空间被谁占了；再查文件类型统计、最大的文件、最旧的文件、临时文件残留和重复文件，右键即可定位、复制路径、算哈希或删除（默认进回收站）。AppData 清理也并在这里。";

    public string EmojiIcon => "💽";

    public string Category => "系统";

    public IReadOnlyList<string> CategoryPath => new[] { "系统" };

    public IReadOnlyList<string> Tags => new[]
    {
        "磁盘", "空间", "占用", "TreeSize", "清理", "大文件", "重复文件", "临时文件", "AppData",
    };

    public int Order => 515;

    public FrameworkElement CreateView()
        => new DiskAnalyzerView { DataContext = new DiskAnalyzerViewModel() };
}
