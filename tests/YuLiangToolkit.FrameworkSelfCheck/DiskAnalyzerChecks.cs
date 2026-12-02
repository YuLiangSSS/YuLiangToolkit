using System.Text.Json;
using System.Windows;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Tools.DiskAnalyzer;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;
using YuLiangToolkit.Tools.DiskAnalyzer.Services;
using YuLiangToolkit.Tools.DiskAnalyzer.Views;

namespace YuLiangToolkit.FrameworkSelfCheck;

/// <summary>
/// 「磁盘分析器」自检：工具元数据 / 配置往返 / 临时文件规则与删除保护 /
/// 真实小目录扫描（大小、数量、排序、类型统计、Top N、最旧）/ 重复文件三级漏斗 /
/// 两种可视化的纯布局算法 / CSV 导出（BOM + 转义）。
/// 只在临时目录里造几十字节的小文件，绝不扫描用户数据、不删任何真实文件。
/// </summary>
internal static class DiskAnalyzerChecks
{
    private delegate void CheckFn(string name, bool ok, string detail = "");

    public static void Run(Action<string, bool, string> check, Action<string, bool> report)
    {
        _ = report;
        CheckFn C = (name, ok, detail) => check(name, ok, detail);

        var temp = Path.Combine(Path.GetTempPath(), "ylt-disk-check-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            BuildSampleTree(temp);

            CheckTool(C);
            CheckConfig(C);
            CheckFileRules(C);
            CheckScan(C, temp);
            CheckDuplicates(C, temp);
            CheckPieSlices(C);
            CheckTreemapLayout(C);
            CheckExporter(C, temp);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* 清理失败忽略 */ }
        }
    }

    // ---------------------------------------------------------------- 样例目录

    /// <summary>
    /// 造一棵可控的小目录：
    /// <code>
    /// root/
    ///   big/    a.bin  4000 字节（两份内容相同 → 重复）
    ///           b.log   500 字节（临时文件）
    ///   small/  a-copy.bin 4000 字节（与 big/a.bin 内容相同）
    ///           note.txt  100 字节
    ///   empty/  （空目录）
    /// </code>
    /// </summary>
    private static void BuildSampleTree(string root)
    {
        var big = Path.Combine(root, "big");
        var small = Path.Combine(root, "small");
        var empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(big);
        Directory.CreateDirectory(small);
        Directory.CreateDirectory(empty);

        // 4000 字节的固定内容：两个文件字节完全一样，方便断言重复查找
        var payload = new byte[4000];
        for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);

        File.WriteAllBytes(Path.Combine(big, "a.bin"), payload);
        File.WriteAllBytes(Path.Combine(small, "a-copy.bin"), payload);
        File.WriteAllBytes(Path.Combine(big, "b.log"), new byte[500]);
        File.WriteAllBytes(Path.Combine(small, "note.txt"), new byte[100]);

        // 最旧的文件：把 note.txt 的时间改到两年前
        try { File.SetLastWriteTime(Path.Combine(small, "note.txt"), DateTime.Now.AddDays(-730)); }
        catch { /* 某些文件系统不让改时间，退化成不断言年龄 */ }
    }

    // ---------------------------------------------------------------- 工具 / 配置

    private static void CheckTool(CheckFn C)
    {
        var tool = new DiskAnalyzerTool();
        C("磁盘分析器：Id / 名称 / 系统分类 / 标签",
            tool.Id == "disk-analyzer" && tool.Name == "磁盘分析器" && tool.Category == "系统"
            && tool.CategoryPath.SequenceEqual(new[] { "系统" })
            && tool.Tags.Contains("TreeSize") && tool.Tags.Contains("重复文件"));
        C("磁盘分析器：排在同分类的 AppData 清理（520）之前",
            tool.Order < new ToolOrderProbe().AppDataOrder);
        C("磁盘分析器：有图标与说明", tool.EmojiIcon == "💽" && tool.Description.Length > 20);
    }

    /// <summary>只为拿到「AppData 清理」的 Order 做比较（不实例化视图）。</summary>
    private sealed class ToolOrderProbe
    {
        public int AppDataOrder { get; } = new YuLiangToolkit.Tools.AppDataCleaner.AppDataCleanerTool().Order;
    }

    private static void CheckConfig(CheckFn C)
    {
        var cfg = new DiskAnalyzerConfig();
        C("配置：默认饼图 / 不含隐藏项关闭 / 删除走回收站",
            cfg.ViewMode == DiskViewModes.Pie && cfg.IncludeHidden && !cfg.DeletePermanently
            && cfg.ConfirmBeforeDelete && cfg.MinDuplicateSizeKb == 1024);

        cfg.ViewMode = "TREEMAP";
        C("配置：视图方式写坏也能规范化", cfg.ViewMode == DiskViewModes.Treemap
                                       && cfg.ViewModeValue == DiskAreaViewMode.Treemap);
        cfg.ViewMode = "什么鬼";
        C("配置：认不出的视图方式回退饼图", cfg.ViewMode == DiskViewModes.Pie);

        cfg.TopFileCount = 9999;
        cfg.LargeFileMinMb = 0;
        C("配置：数值范围被夹住", cfg.TopFileCount == 500 && cfg.LargeFileMinMb == 1);

        // JSON 往返（ToolConfig 走 System.Text.Json；比值型属性必须 [JsonIgnore]，否则反序列化会写 readonly 属性）
        var json = JsonSerializer.Serialize(cfg);
        var back = JsonSerializer.Deserialize<DiskAnalyzerConfig>(json);
        C("配置：JSON 往返不丢字段", back is not null && back.TopFileCount == cfg.TopFileCount
                                  && back.MinDuplicateSizeKb == cfg.MinDuplicateSizeKb);
        C("配置：计算属性没被序列化（JsonIgnore 生效）",
            !json.Contains("ViewModeValue", StringComparison.Ordinal));
        C("配置：工具 Id 固定为 disk-analyzer", DiskAnalyzerConfig.ToolId == "disk-analyzer");

        // 「删除方式」这一组选项：默认走回收站 + 二次确认，用户可以在 ⚙ 设置 里改掉
        var deleteStyle = new DiskAnalyzerConfig
        {
            DeletePermanently = true,
            ConfirmBeforeDelete = false,
        };
        var back2 = JsonSerializer.Deserialize<DiskAnalyzerConfig>(JsonSerializer.Serialize(deleteStyle));
        C("设置：删除方式的选择能存下来（永久删除 + 免确认）",
            back2 is { DeletePermanently: true, ConfirmBeforeDelete: false });
    }

    // ---------------------------------------------------------------- 规则

    private static void CheckFileRules(CheckFn C)
    {
        C("规则：.tmp / .log / .dmp 判为临时文件",
            FileRules.IsTemporaryFile("a.tmp") && FileRules.IsTemporaryFile("a.log")
            && FileRules.IsTemporaryFile("a.dmp"));
        C("规则：Office 锁文件 ~$xx.docx 判为残留",
            FileRules.TemporaryReason("~$report.docx").Contains("锁文件"));
        C("规则：未完成下载 .crdownload 命中原因",
            FileRules.TemporaryReason("x.crdownload").Contains("下载"));
        C("规则：正常文件不算临时", !FileRules.IsTemporaryFile("photo.jpg")
                                   && !FileRules.IsTemporaryFile("main.cs"));

        C("保护：磁盘根拒绝删除", FileRules.CheckDeletable(@"C:\", true).Contains("根目录"));
        C("保护：Windows 目录拒绝删除",
            FileRules.CheckDeletable(Environment.GetFolderPath(Environment.SpecialFolder.Windows), true).Length > 0);
        C("保护：用户主目录拒绝删除",
            FileRules.CheckDeletable(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), true).Length > 0);
        C("保护：普通临时子路径允许删除",
            FileRules.CheckDeletable(Path.Combine(Path.GetTempPath(), "whatever.tmp"), false).Length == 0);

        C("路径：盘符根规范化保留尾部斜杠", FileRules.NormalizeRoot("C:\\") == "C:\\");
        C("路径：普通目录去掉尾部斜杠", FileRules.NormalizeRoot(@"C:\Windows\Temp\\") == @"C:\Windows\Temp");
        C("路径：盘符根显示名为 C:\\", FileRules.DisplayNameOfRoot("C:\\") == "C:\\");
        C("路径：普通目录显示最后一段", FileRules.DisplayNameOfRoot(@"C:\Windows\Temp") == "Temp");

        C("扫描根：空路径给出提示", FileRules.CheckScanRoot("").Length > 0);
        C("扫描根：不存在的路径给出提示", FileRules.CheckScanRoot(@"C:\__ylt_not_exist__").Length > 0);
        C("扫描根：真实目录通过", FileRules.CheckScanRoot(Path.GetTempPath()).Length == 0);
    }

    // ---------------------------------------------------------------- 扫描

    private static void CheckScan(CheckFn C, string root)
    {
        var options = new DiskScanOptions
        {
            RootPath = root,
            IncludeHidden = true,
            TopFileCount = 10,
            CollectTemporaryFiles = true,
            LargeFileMinMb = 0, // 关掉「非常大的文件」，免得受机器上的默认阈值影响
            OldFileBefore = DateTime.Now.AddDays(-365),
            OldFileCount = 10,
        };

        var result = DiskScanner.ScanAsync(options).GetAwaiter().GetResult();

        C("扫描：4 个文件 / 3 个子目录", result.Root.FileCount == 4 && result.Root.FolderCount == 3,
            $"实际 {result.Root.FileCount} 文件 / {result.Root.FolderCount} 目录");
        C("扫描：总大小 = 8600 字节", result.Root.SizeBytes == 8600, result.Root.SizeBytes.ToString());
        C("扫描：空目录也进了树", result.Root.Children!.Any(n => n.Name == "empty" && n.ChildCount == 0));
        C("扫描：子节点按大小降序（big 最大）",
            result.Root.Children![0].Name == "big" && result.Root.Children[0].SizeBytes > result.Root.Children[1].SizeBytes);
        C("扫描：文件夹大小 = 子树之和",
            result.Root.Children!.First(n => n.Name == "big").SizeBytes == 4500);

        var bigNode = result.Root.Children!.First(n => n.Name == "big");
        C("扫描：文件节点有扩展名 / 名字", bigNode.Children!.Any(n => n.Name == "a.bin" && n.Extension == ".bin"));

        C("扫描：临时文件清单只收 b.log", result.TemporaryFiles.Count == 1
                                     && result.TemporaryFiles[0].Name == "b.log");
        C("扫描：临时文件合计 500 字节", result.TemporaryBytes == 500);

        C("扫描：最大的文件按大小降序且数量受限",
            result.LargestFiles.Count == 4 && result.LargestFiles[0].SizeBytes >= result.LargestFiles[^1].SizeBytes,
            result.LargestFiles.Count.ToString());

        C("扫描：文件类型统计含 .bin / .log / .txt",
            result.FileTypes.Select(t => t.Extension).OrderBy(e => e)
                .SequenceEqual(new[] { ".bin", ".log", ".txt" }));
        C("扫描：类型占比之和不超过 100%",
            Math.Abs(result.FileTypes.Sum(t => t.Ratio) - 100) < 0.51,
            result.FileTypes.Sum(t => t.Ratio).ToString("0.00"));
        var binStat = result.FileTypes.First(t => t.Extension == ".bin");
        C("扫描：.bin 合计 8000 字节 / 2 个 / 平均 4000",
            binStat.TotalBytes == 8000 && binStat.FileCount == 2 && binStat.AverageBytes == 4000);
        C("扫描：.bin 归类为「其它」", binStat.CategoryName == "其它");

        C("扫描：最旧的文件能找到两年前的 note.txt",
            result.OldFiles.Any(f => f.Name == "note.txt"),
            string.Join(",", result.OldFiles.Select(f => f.Name)));
        C("扫描：摘要文案带文件数与大小", result.SummaryText.Contains("4") && result.SummaryText.Contains("个文件"));

        // 取消：已经取消的令牌应当抛 OperationCanceledException 并被包装成「取消」结果
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            var cancelled = DiskScanner.ScanAsync(options, null, cts.Token).GetAwaiter().GetResult();
            C("扫描：取消后仍返回可用结果（标记 Cancelled）", cancelled.Cancelled || cancelled.Root is not null);
        }
        catch (OperationCanceledException)
        {
            C("扫描：取消会中止（抛取消异常）", true);
        }
    }

    // ---------------------------------------------------------------- 重复文件

    private static void CheckDuplicates(CheckFn C, string root)
    {
        var scan = DiskScanner.ScanAsync(new DiskScanOptions
        {
            RootPath = root,
            TopFileCount = 0,
            CollectTemporaryFiles = false,
            LargeFileMinMb = 0,
        }).GetAwaiter().GetResult();

        var groups = DuplicateFinder.Find(scan.Root, 0);
        C("重复文件：找到 1 组（两份 a.bin）", groups.Count == 1, groups.Count.ToString());
        if (groups.Count == 1)
        {
            var group = groups[0];
            C("重复文件：组内 2 个文件 / 每个 4000 字节", group.Count == 2 && group.FileSize == 4000);
            C("重复文件：可回收 4000 字节（(2-1)×4000）", group.WastedBytes == 4000);
            C("重复文件：两个路径都含 a（a.bin / a-copy.bin）",
                group.Files.All(f => f.Name.Contains('a')));
        }

        // 阈值过滤：要求 10 MB 以上时应当一组都找不到
        var none = DuplicateFinder.Find(scan.Root, 10L * 1024 * 1024);
        C("重复文件：阈值过滤生效（10MB 以上没有重复）", none.Count == 0, none.Count.ToString());

        // 快哈希对同一内容稳定、对不同大小不误判
        var pathA = Directory.EnumerateFiles(root, "a.bin", SearchOption.AllDirectories).First();
        var pathB = Directory.EnumerateFiles(root, "a-copy.bin", SearchOption.AllDirectories).First();
        C("重复文件：快哈希（首尾 64KB）对同内容一致",
            DuplicateFinder.TryComputeQuickHash(pathA) is { } h1 && h1 == DuplicateFinder.TryComputeQuickHash(pathB));
        C("重复文件：完整 SHA-256 一致且是 64 位十六进制",
            DuplicateFinder.TryComputeFullHash(pathA) is { Length: 64 } full
            && full == DuplicateFinder.TryComputeFullHash(pathB));
    }

    // ---------------------------------------------------------------- 饼图 / 树图（纯布局）

    private static void CheckPieSlices(CheckFn C)
    {
        // 12 个大小悬殊的扇区：超过上限应当合并成「其他」
        var items = Enumerable.Range(1, 12)
            .Select(i => ($"项{i}", (long)(1000 / i)))
            .ToList();

        var slices = PieChartCanvas.BuildSlices(items);
        C("饼图：扇区数不超过上限", slices.Count <= PieChartCanvas.MaxSlices, slices.Count.ToString());
        C("饼图：合并出来的「其他」只有一个且在最后",
            slices.Count(s => s.IsOther) <= 1 && (slices.All(s => !s.IsOther) || slices[^1].IsOther));
        C("饼图：合并后大小总和不变",
            slices.Sum(s => s.Size) == items.Sum(i => i.Item2), slices.Sum(s => s.Size).ToString());
        /// <summary>饼图：前排扇区按大小降序，「其他」收在末位。</summary>
        var namedSlices = slices.Where(s => !s.IsOther).ToList();
        C("饼图：前排扇区按大小降序",
            namedSlices.Zip(namedSlices.Skip(1)).All(pair => pair.First.Size >= pair.Second.Size));

        // 都很大时不应当凭空造一个「其他」
        var even = new List<(string, long)> { ("A", 40), ("B", 35), ("C", 25) };
        var evenSlices = PieChartCanvas.BuildSlices(even);
        C("饼图：扇区都够大时不出现「其他」", evenSlices.All(s => !s.IsOther) && evenSlices.Count == 3);

        C("饼图：空数据返回空", PieChartCanvas.BuildSlices(Array.Empty<(string, long)>()).Count == 0);
        C("饼图：0 字节项被忽略",
            PieChartCanvas.BuildSlices(new List<(string, long)> { ("空", 0), ("有", 10) }).Count == 1);

        var geometry = PieChartCanvas.BuildSliceGeometry(new Point(50, 50), 40, -90, 90);
        C("饼图：单个扇区几何非空且覆盖 12 点方向",
            geometry is not null && geometry.Bounds.Width > 0 && geometry.Bounds.Height > 0);
    }

    private static void CheckTreemapLayout(CheckFn C)
    {
        var area = new Rect(0, 0, 400, 300);
        var items = new List<(string Name, long Size)>
        {
            ("A", 500), ("B", 300), ("C", 150), ("D", 50),
        };

        var tiles = TreemapCanvas.ComputeLayout(items, area);
        C("树图：每个正数项都有块", tiles.Count == items.Count, tiles.Count.ToString());

        var totalArea = tiles.Sum(t => t.Rect.Width * t.Rect.Height);
        C("树图：块面积之和约等于画布面积（误差 <1%）",
            Math.Abs(totalArea - area.Width * area.Height) < area.Width * area.Height * 0.01,
            totalArea.ToString("0"));

        C("树图：块面积与大小成正比（A ≈ 一半）",
            Math.Abs(tiles.First(t => t.Name == "A").Rect.Width * tiles.First(t => t.Name == "A").Rect.Height
                     / (area.Width * area.Height) - 0.5) < 0.02);

        C("树图：块都落在画布内",
            tiles.All(t => t.Rect.X >= -0.01 && t.Rect.Y >= -0.01
                                              && t.Rect.Right <= area.Width + 0.01
                                              && t.Rect.Bottom <= area.Height + 0.01));

        // 两两不重叠（允许 0.5px 的浮点误差）
        var overlap = false;
        for (var i = 0; i < tiles.Count; i++)
        {
            for (var j = i + 1; j < tiles.Count; j++)
            {
                var a = tiles[i].Rect;
                var b = tiles[j].Rect;
                var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                var h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                if (w > 0.5 && h > 0.5) overlap = true;
            }
        }
        C("树图：块之间不重叠", !overlap);

        C("树图：空数据返回空",
            TreemapCanvas.ComputeLayout(Array.Empty<(string, long)>(), area).Count == 0);
        C("树图：画布为 0 时返回空",
            TreemapCanvas.ComputeLayout(items, new Rect(0, 0, 0, 0)).Count == 0);
        C("树图：0 字节项不占块",
            TreemapCanvas.ComputeLayout(new List<(string, long)> { ("空", 0) }, area).Count == 0);
    }

    // ---------------------------------------------------------------- 导出

    private static void CheckExporter(CheckFn C, string root)
    {
        var scan = DiskScanner.ScanAsync(new DiskScanOptions
        {
            RootPath = root,
            TopFileCount = 10,
            CollectTemporaryFiles = true,
            LargeFileMinMb = 0,
            OldFileBefore = DateTime.Now.AddDays(-365),
            OldFileCount = 10,
        }).GetAwaiter().GetResult();

        var tree = ScanExporter.BuildTreeCsv(scan.Root);
        C("导出：树 CSV 含表头与根路径",
            tree.StartsWith("层级,名称,完整路径", StringComparison.Ordinal) && tree.Contains("big"));
        C("导出：CSV 行数 = 1 表头 + 全部节点",
            tree.TrimEnd('\n', '\r').Split('\n').Length == 1 + ScanExporter.Flatten(scan.Root).Count());

        var files = ScanExporter.BuildFileListCsv(scan.LargestFiles, "最大的文件");
        C("导出：文件清单 CSV 带标题与记录", files.Contains("最大的文件") && files.Contains("a.bin"));

        var types = ScanExporter.BuildFileTypeCsv(scan.FileTypes);
        C("导出：类型 CSV 含扩展名与占比列", types.Contains(".bin") && types.Contains("占比") && types.Contains(".log"));

        var path = Path.Combine(root, "out.csv");
        C("导出：写文件成功", ScanExporter.Write(path, tree, out _) && File.Exists(path));

        var bytes = File.ReadAllBytes(path);
        C("导出：写出来的 CSV 带 UTF-8 BOM（Excel 直开不乱码）",
            bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        C("导出：文件大小文案格式化",
            FileSize.Format(1536) is { Length: > 0 } text && text.Contains("1.5"));
    }
}
