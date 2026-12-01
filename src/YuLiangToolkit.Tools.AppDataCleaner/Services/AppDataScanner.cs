using System.Diagnostics;
using System.IO;
using YuLiangToolkit.Tools.AppDataCleaner.Models;

namespace YuLiangToolkit.Tools.AppDataCleaner.Services;

/// <summary>扫描进度（用于界面状态栏 / 进度条）。</summary>
public sealed record AppDataScanProgress(int Current, int Total, string CurrentName)
{
    /// <summary>0.0 ~ 1.0。</summary>
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Current / Total, 0, 1);
}

/// <summary>
/// AppData 顶层扫描器：枚举三个根目录的顶层文件 / 文件夹，递归统计大小，并匹配已安装应用。
/// 全部在后台线程执行；不修改任何文件。
/// </summary>
public static class AppDataScanner
{
    /// <summary>单个文件夹最多统计多少个文件（避免某个巨大目录卡死；超出标为估算值）。</summary>
    public const int MaxFilesPerFolder = 30_000;

    /// <summary>单个文件夹最多花多少毫秒统计（超时标为估算值，保证整体扫描能在可接受时间内结束）。</summary>
    public const int MaxMillisecondsPerFolder = 1500;

    /// <summary>后台扫描（不修改磁盘）。</summary>
    public static Task<IReadOnlyList<AppDataItem>> ScanAsync(AppDataCleanerConfig config,
        IProgress<AppDataScanProgress>? progress = null, CancellationToken cancellationToken = default)
        => Task.Run(() => ScanCore(config, progress, cancellationToken), cancellationToken);

    private static IReadOnlyList<AppDataItem> ScanCore(AppDataCleanerConfig config,
        IProgress<AppDataScanProgress>? progress, CancellationToken cancellationToken)
    {
        var roots = AppDataRules.GetRoots()
            .Where(root => root.Kind switch
            {
                AppDataRootKind.Local => config.IncludeLocal,
                AppDataRootKind.Roaming => config.IncludeRoaming,
                AppDataRootKind.LocalLow => config.IncludeLocalLow,
                _ => false,
            })
            .ToList();

        var entries = new List<(AppDataRootKind Kind, string Path, bool IsDirectory)>();
        foreach (var (kind, root) in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if (attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        entries.Add((kind, path, attributes.HasFlag(FileAttributes.Directory)));
                    }
                    catch
                    {
                        // 单个条目读不到就跳过
                    }
                }
            }
            catch
            {
                // 根目录不可读就跳过
            }
        }

        var result = new List<AppDataItem>(entries.Count);
        var index = 0;
        foreach (var (kind, path, isDirectory) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;
            var name = Path.GetFileName(path);
            progress?.Report(new AppDataScanProgress(index, entries.Count, name));

            var app = AppRegistryIndex.Default.Match(name);
            var classification = AppDataRules.IsProtectedName(name)
                ? new AppDataClassification(AppDataRiskLevel.Protected,
                    "系统 / 平台目录，删了可能影响 Windows 或已安装程序", "不要删除")
                : AppDataRules.Classify(name, isDirectory);

            // 系统保护目录（Microsoft / Packages / Programs…）通常几十万文件，统计它们只会让扫描卡半天；
            // 反正也不允许删除，直接标「大小未知」。
            var measureIt = classification.Level != AppDataRiskLevel.Protected;
            var (size, estimate) = measureIt ? Measure(path, isDirectory, cancellationToken) : (0, false);

            DateTime lastWrite;
            try
            {
                lastWrite = isDirectory ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);
            }
            catch
            {
                lastWrite = DateTime.MinValue;
            }

            result.Add(new AppDataItem(path, name, kind, isDirectory, size, lastWrite, estimate,
                app?.DisplayName ?? "", app?.Publisher ?? "", classification,
                isSizeUnknown: !measureIt));
        }

        return result;
    }

    private static (long Size, bool Estimate) Measure(string path, bool isDirectory, CancellationToken cancellationToken)
    {
        if (!isDirectory)
        {
            try { return (new FileInfo(path).Length, false); }
            catch { return (0, true); }
        }

        try
        {
            long total = 0;
            var count = 0;
            var watch = Stopwatch.StartNew();
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // 单个文件可能正被占用 / 无权限，忽略
                }

                if (++count >= MaxFilesPerFolder || watch.ElapsedMilliseconds >= MaxMillisecondsPerFolder)
                    return (total, true);
            }
            return (total, false);
        }
        catch
        {
            return (0, true);
        }
    }
}
