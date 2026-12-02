using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Services;

/// <summary>
/// 磁盘扫描引擎：把一棵目录树完整枚举一遍，算出每个节点（直到每个文件）的大小与数量，
/// 顺带收集「最大的文件 / 临时文件 / 非常大的文件 / 最旧的文件 / 扩展名统计」。
///
/// <para><b>实现要点</b>：</para>
/// <list type="bullet">
///   <item>用 <see cref="FileSystemEnumerable{TResult}"/> 直接拿 <c>FileSystemEntry</c>，
///         一次遍历同时读到「名字 / 大小 / 修改时间 / 是否目录 / 属性」，
///         比 <c>Directory.GetFiles</c> + <c>FileInfo</c> 少一半以上系统调用；</item>
///   <item>按目录并行（<c>Parallel.ForEach</c>）：同一目录内的枚举是串行的，
///         不受机械盘随机寻道拖累，而不同目录并行能把 SSD 的队列深度吃满；</item>
///   <item>重解析点（junction / symlink）一律跳过：不然 <c>C:\Users\…\Application Data</c> 这类环会无限递归；</item>
///   <item>没权限 / 被占用的条目只计数（<see cref="DiskScanResult.SkippedCount"/>），不中断整体扫描；</item>
///   <item>取消随时生效（<see cref="CancellationToken"/>），已扫到的部分照样返回可用结果。</item>
/// </list>
/// </summary>
public static class DiskScanner
{
    /// <summary>进度回调最小间隔（会频繁进账，节流后再交给界面）。</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(180);

    /// <summary>扫描一棵目录树（后台线程执行；不修改任何文件）。</summary>
    public static Task<DiskScanResult> ScanAsync(DiskScanOptions options,
        IProgress<DiskScanProgress>? progress = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Scan(options, progress, cancellationToken), cancellationToken);

    private static DiskScanResult Scan(DiskScanOptions options, IProgress<DiskScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTime.Now;
        var watch = Stopwatch.StartNew();

        var rootPath = FileRules.NormalizeRoot(options.RootPath);
        var rootName = FileRules.DisplayNameOfRoot(rootPath);
        var root = new DiskNode(rootName, rootPath, true, 0);

        var state = new ScanState(options, cancellationToken);
        var rootStat = new DirectoryStat();

        try
        {
            ScanDirectory(root, rootStat, state, progress, watch);
        }
        catch (OperationCanceledException)
        {
            state.Cancelled = true;
        }

        root.Accumulate(rootStat.SizeBytes, rootStat.FileCount, rootStat.FolderCount, rootStat.LastWrite);
        root.Children ??= new List<DiskNode>();
        SortRecursively(root);

        watch.Stop();

        state.BuildSnapshots(root.SizeBytes);
        return state.BuildResult(root, startedAt, watch.Elapsed);
    }

    /// <summary>
    /// 递归扫描一个目录：枚举 → 文件直接结算 → 子目录用 <see cref="Parallel.ForEach"/> 并行。
    /// </summary>
    private static void ScanDirectory(DiskNode node, DirectoryStat stat, ScanState state,
        IProgress<DiskScanProgress>? progress, Stopwatch watch)
    {
        state.ThrowIfCancelled();

        var children = new List<DiskNode>();
        var pendingDirectories = new List<(DiskNode Node, DirectoryStat Stat)>();

        foreach (var entry in EnumerateEntries(node.FullPath, state.Options.IncludeHidden, state))
        {
            state.ThrowIfCancelled();
            state.ReportProgress(progress, node.FullPath, watch);

            if (entry.IsDirectory)
            {
                var child = new DiskNode(entry.Name, entry.FullPath, true, node.Depth + 1) { Parent = node };
                children.Add(child);
                pendingDirectories.Add((child, new DirectoryStat()));
                continue;
            }

            // ---- 文件：直接进账，不需要再开任务 ----
            var file = new DiskNode(entry.Name, entry.FullPath, false, node.Depth + 1)
            {
                Parent = node,
                SizeBytes = entry.Size,
                FileCount = 1,
                LastWriteTime = entry.LastWriteTime,
            };
            children.Add(file);

            stat.Add(entry.Size, 1, 0, entry.LastWriteTime);
            state.AddFile(entry.FullPath, entry.Size, entry.LastWriteTime);
        }

        node.Children = children;

        // 本目录里的子目录并行展开
        if (pendingDirectories.Count > 0)
        {
            var parallelOptions = new ParallelOptions
            {
                CancellationToken = state.Token,
                MaxDegreeOfParallelism = Environment.ProcessorCount,
            };

            Parallel.ForEach(pendingDirectories, parallelOptions, item =>
                ScanDirectory(item.Node, item.Stat, state, progress, watch));
        }

        // 子目录扫完才知道它们的大小 → 汇总到自己头上（子目录本身也算一个文件夹）
        foreach (var (childNode, childStat) in pendingDirectories)
        {
            childNode.Accumulate(childStat.SizeBytes, childStat.FileCount, childStat.FolderCount, childStat.LastWrite);
            childNode.Children ??= new List<DiskNode>();
            stat.Add(childStat.SizeBytes, childStat.FileCount, childStat.FolderCount + 1, childStat.LastWrite);
        }
    }

    /// <summary>把一个目录的直接子项读一遍（跳过重解析点，读不到就记一笔跳过）。</summary>
    private static IReadOnlyList<EntryInfo> EnumerateEntries(string directory, bool includeHidden, ScanState state)
    {
        var result = new List<EntryInfo>();

        FileSystemEnumerable<EntryInfo> enumerable;
        try
        {
            enumerable = new FileSystemEnumerable<EntryInfo>(directory, static (ref FileSystemEntry entry) =>
            {
                var isDirectory = entry.IsDirectory;
                return new EntryInfo(
                    entry.FileName.ToString(),
                    entry.ToFullPath(),
                    isDirectory,
                    isDirectory ? 0 : entry.Length,
                    entry.LastWriteTimeUtc.LocalDateTime,
                    entry.Attributes);
            })
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    includeHidden || (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0,
                // 递归由我们自己控制：外层已经按目录多线程并行，这里不再下潜
                ShouldRecursePredicate = (ref FileSystemEntry entry) => false,
            };
        }
        catch
        {
            state.AddSkipped();
            return result;
        }

        try
        {
            foreach (var info in enumerable)
            {
                if (info.IsReparsePoint) continue;
                result.Add(info);
            }
        }
        catch
        {
            // 枚举中途出错：已经拿到的条目照样用，记一笔跳过
            state.AddSkipped();
        }

        return result;
    }

    /// <summary>逐层把子节点按大小降序排好（界面按层级懒加载，排序一次就够）。</summary>
    private static void SortRecursively(DiskNode node)
    {
        if (node.Children is not { Count: > 0 } children) return;
        node.SortChildrenDescending();
        foreach (var child in children)
            if (child.IsDirectory) SortRecursively(child);
    }

    /// <summary>单个条目的枚举结果（少一层 FileInfo）。</summary>
    private readonly record struct EntryInfo(
        string Name,
        string FullPath,
        bool IsDirectory,
        long Size,
        DateTime LastWriteTime,
        FileAttributes Attributes)
    {
        /// <summary>是否重解析点（junction / symlink，必须跳过，否则会无限递归）。</summary>
        public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
    }

    /// <summary>一个目录的聚合容器（并行分支各写各的，最后合并到父目录）。</summary>
    private sealed class DirectoryStat
    {
        public long SizeBytes;
        public int FileCount;
        public int FolderCount;
        public DateTime LastWrite = DateTime.MinValue;

        public void Add(long size, int files, int folders, DateTime lastWrite)
        {
            SizeBytes += size;
            FileCount += files;
            FolderCount += folders;
            if (lastWrite > LastWrite) LastWrite = lastWrite;
        }
    }

    /// <summary>扫描过程中的共享状态（线程安全计数 + 收集器 + 节流进度）。</summary>
    private sealed class ScanState
    {
        private const int MaxFileTypeRows = 200;

        private readonly ConcurrentDictionary<string, FileTypeAccumulator> _types = new(StringComparer.OrdinalIgnoreCase);

        // 小顶堆：堆顶是当前「最小的那个」，新文件比它大就顶掉它 —— 这样只留最大的 N 个
        private readonly PriorityQueue<DiskFileEntry, long> _largest = new();
        private readonly List<DiskFileEntry> _large = new();
        private readonly List<DiskFileEntry> _temporary = new();
        private readonly List<DiskFileEntry> _old = new();
        private readonly object _collectLock = new();

        private long _bytes;
        private int _files;
        private long _lastProgressTicks;
        private int _skipped;

        private List<DiskFileEntry> _largestSnapshot = new();
        private List<DiskFileEntry> _largeSnapshot = new();
        private List<DiskFileEntry> _temporarySnapshot = new();
        private List<DiskFileEntry> _oldSnapshot = new();
        private List<FileTypeStat> _fileTypeSnapshot = new();

        public ScanState(DiskScanOptions options, CancellationToken token)
        {
            Options = options;
            Token = token;
        }

        public DiskScanOptions Options { get; }

        public CancellationToken Token { get; }

        public bool Cancelled { get; set; }

        public int SkippedCount => Volatile.Read(ref _skipped);

        public void ThrowIfCancelled() => Token.ThrowIfCancellationRequested();

        public void AddSkipped() => Interlocked.Increment(ref _skipped);

        /// <summary>结算一个文件：计数 + 类型统计 + 各类清单。</summary>
        public void AddFile(string fullPath, long size, DateTime lastWrite)
        {
            Interlocked.Add(ref _bytes, size);
            Interlocked.Increment(ref _files);

            var name = Path.GetFileName(fullPath);
            var extension = Path.GetExtension(name).ToLowerInvariant();
            _types.GetOrAdd(extension, static _ => new FileTypeAccumulator()).Add(size);

            var reason = Options.CollectTemporaryFiles ? FileRules.TemporaryReason(name) : "";
            var isLarge = Options.LargeFileMinMb > 0 && size >= (long)Options.LargeFileMinMb * 1024 * 1024;
            var isOld = Options.OldFileBefore > DateTime.MinValue && Options.OldFileCount > 0 &&
                        lastWrite != default && lastWrite < Options.OldFileBefore;

            if (Options.TopFileCount <= 0 && !isLarge && reason.Length == 0 && !isOld) return;

            // 这几份清单都要写，共用一把锁（相对于磁盘 IO，这点竞争可以忽略）
            lock (_collectLock)
            {
                if (Options.TopFileCount > 0)
                {
                    if (_largest.Count < Options.TopFileCount)
                    {
                        _largest.Enqueue(new DiskFileEntry(fullPath, size, lastWrite), size);
                    }
                    else if (_largest.TryPeek(out _, out var smallest) && size > smallest)
                    {
                        _largest.Enqueue(new DiskFileEntry(fullPath, size, lastWrite), size);
                        _largest.Dequeue();
                    }
                }

                if (isLarge) _large.Add(new DiskFileEntry(fullPath, size, lastWrite, $"超过 {Options.LargeFileMinMb} MB"));

                if (reason.Length > 0) _temporary.Add(new DiskFileEntry(fullPath, size, lastWrite, reason));

                if (isOld)
                {
                    _old.Add(new DiskFileEntry(fullPath, size, lastWrite, $"早于 {Options.OldFileBefore:yyyy-MM-dd}"));
                    // 只留最早的 N 条，别让几十万条旧文件全留在内存里
                    if (_old.Count > Options.OldFileCount * 4)
                    {
                        _old.Sort(static (a, b) => a.LastWriteTime.CompareTo(b.LastWriteTime));
                        _old.RemoveRange(Options.OldFileCount, _old.Count - Options.OldFileCount);
                    }
                }
            }
        }

        /// <summary>节流地把进度报给界面（180ms 一次，避免 UI 线程被进度刷爆）。</summary>
        public void ReportProgress(IProgress<DiskScanProgress>? progress, string currentPath, Stopwatch watch)
        {
            if (progress is null) return;

            var now = Stopwatch.GetTimestamp();
            var last = Interlocked.Read(ref _lastProgressTicks);
            if (last != 0 && Stopwatch.GetElapsedTime(last, now) < ProgressInterval) return;
            Interlocked.Exchange(ref _lastProgressTicks, now);

            progress.Report(new DiskScanProgress(
                Interlocked.Read(ref _bytes),
                Volatile.Read(ref _files),
                0,
                currentPath,
                watch.Elapsed));
        }

        /// <summary>扫描结束后把收集器换算成快照（排序 + 截断，之后不再变化）。</summary>
        public void BuildSnapshots(long totalBytes)
        {
            lock (_collectLock)
            {
                _largestSnapshot = new List<DiskFileEntry>(_largest.Count);
                while (_largest.TryDequeue(out var entry, out _)) _largestSnapshot.Add(entry);
                _largestSnapshot.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

                _largeSnapshot = new List<DiskFileEntry>(_large);
                _largeSnapshot.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

                _temporarySnapshot = new List<DiskFileEntry>(_temporary);
                _temporarySnapshot.Sort(static (a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

                _oldSnapshot = new List<DiskFileEntry>(_old);
                _oldSnapshot.Sort(static (a, b) => a.LastWriteTime.CompareTo(b.LastWriteTime));
                if (_oldSnapshot.Count > Options.OldFileCount && Options.OldFileCount > 0)
                    _oldSnapshot.RemoveRange(Options.OldFileCount, _oldSnapshot.Count - Options.OldFileCount);
            }

            var stats = new List<FileTypeStat>(_types.Count);
            foreach (var (extension, accumulator) in _types)
            {
                stats.Add(new FileTypeStat(extension, accumulator.Count, accumulator.Total, accumulator.Max)
                {
                    Ratio = totalBytes <= 0 ? 0 : Math.Clamp((double)accumulator.Total * 100.0 / totalBytes, 0, 100),
                });
            }

            stats.Sort(static (a, b) => b.TotalBytes.CompareTo(a.TotalBytes));
            _fileTypeSnapshot = stats.Count > MaxFileTypeRows ? stats.GetRange(0, MaxFileTypeRows) : stats;
        }

        /// <summary>组装最终结果。</summary>
        public DiskScanResult BuildResult(DiskNode root, DateTime startedAt, TimeSpan elapsed) => new()
        {
            Root = root,
            StartedAt = startedAt,
            Elapsed = elapsed,
            SkippedCount = SkippedCount,
            Cancelled = Cancelled,
            LargestFiles = _largestSnapshot,
            TemporaryFiles = _temporarySnapshot,
            TemporaryBytes = _temporarySnapshot.Sum(static f => f.SizeBytes),
            LargeFiles = _largeSnapshot,
            OldFiles = _oldSnapshot,
            FileTypes = _fileTypeSnapshot,
        };

        /// <summary>某个扩展名的累加器。</summary>
        private sealed class FileTypeAccumulator
        {
            public int Count;
            public long Total;
            public long Max;

            public void Add(long size)
            {
                Count++;
                Total += size;
                if (size > Max) Max = size;
            }
        }
    }
}
