using System.Text;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Services;

/// <summary>
/// 报告导出：把当前树 / 当前列表导成 CSV（Excel 能直接打开，UTF-8 with BOM）。
/// 纯字符串处理，写盘失败返回中文原因。
/// </summary>
public static class ScanExporter
{
    /// <summary>导出目录树（每个节点一行：层级、名称、完整路径、大小、文件数、文件夹数、占比、修改时间）。</summary>
    public static string BuildTreeCsv(DiskNode root)
    {
        var builder = new StringBuilder();
        builder.AppendLine("层级,名称,完整路径,是否文件夹,大小（字节）,大小,文件数,文件夹数,占根百分比,最后修改");

        var rootSize = Math.Max(1, root.SizeBytes);
        foreach (var node in Flatten(root))
        {
            var ratio = (double)node.SizeBytes * 100.0 / rootSize;
            builder.AppendLine(string.Join(",",
                node.Depth.ToString(),
                Csv(node.Name),
                Csv(node.FullPath),
                node.IsDirectory ? "是" : "否",
                node.SizeBytes.ToString(),
                Csv(node.SizeText),
                node.FileCount.ToString(),
                node.FolderCount.ToString(),
                ratio.ToString("0.00"),
                Csv(node.ModifiedText)));
        }

        return builder.ToString();
    }

    /// <summary>导出文件列表（最大 / 临时 / 最旧都共用：名称、完整路径、大小、修改时间、原因）。</summary>
    public static string BuildFileListCsv(IEnumerable<DiskFileEntry> files, string title)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"{Csv(title)} — 名称,完整路径,大小（字节）,大小,修改时间,原因");

        foreach (var file in files)
        {
            builder.AppendLine(string.Join(",",
                Csv(file.Name),
                Csv(file.FullPath),
                file.SizeBytes.ToString(),
                Csv(file.SizeText),
                Csv(file.ModifiedText),
                Csv(file.Reason)));
        }

        return builder.ToString();
    }

    /// <summary>导出文件类型统计。</summary>
    public static string BuildFileTypeCsv(IEnumerable<FileTypeStat> stats)
    {
        var builder = new StringBuilder();
        builder.AppendLine("扩展名,大类,文件数,合计大小（字节）,合计大小,平均大小,最大单文件,占比");

        foreach (var stat in stats)
        {
            builder.AppendLine(string.Join(",",
                Csv(string.IsNullOrEmpty(stat.Extension) ? "(无扩展名)" : stat.Extension),
                Csv(stat.CategoryName),
                stat.FileCount.ToString(),
                stat.TotalBytes.ToString(),
                Csv(stat.TotalText),
                Csv(stat.AverageText),
                Csv(stat.MaxText),
                stat.Ratio.ToString("0.00")));
        }

        return builder.ToString();
    }

    /// <summary>导出重复文件清单（每组一段：组头 + 组内文件）。</summary>
    public static string BuildDuplicateCsv(IEnumerable<DuplicateGroup> groups)
    {
        var builder = new StringBuilder();
        builder.AppendLine("组号,SHA-256,文件数,单文件大小,可回收空间,路径");

        var index = 0;
        foreach (var group in groups)
        {
            index++;
            foreach (var file in group.Files)
            {
                builder.AppendLine(string.Join(",",
                    index.ToString(),
                    Csv(group.Hash),
                    group.Count.ToString(),
                    Csv(group.SizeText),
                    Csv(group.WastedText),
                    Csv(file.FullPath)));
            }
        }

        return builder.ToString();
    }

    /// <summary>写盘（UTF-8 with BOM，Excel 打开中文不乱码）。</summary>
    public static bool Write(string path, string content, out string error)
    {
        error = "";
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, content, new UTF8Encoding(true));
            return true;
        }
        catch (Exception ex)
        {
            error = "导出失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>先序展平整棵树。</summary>
    public static IEnumerable<DiskNode> Flatten(DiskNode root)
    {
        var stack = new Stack<DiskNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            if (node.Children is not { Count: > 0 } children) continue;
            // 逆序压栈，弹出时保持「按大小降序」的顺序
            for (var i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        }
    }

    private static string Csv(string? value)
    {
        var text = value ?? "";
        if (text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
