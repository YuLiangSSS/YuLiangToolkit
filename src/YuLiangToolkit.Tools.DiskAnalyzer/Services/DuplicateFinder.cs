using System.Collections.Concurrent;
using System.Security.Cryptography;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Services;

/// <summary>
/// 重复文件查找：三级漏斗，避免「全盘算 SHA-256」那种慢到没法用的做法。
/// <list type="number">
///   <item>按文件大小分组 —— 大小不同的绝不可能是同一内容（全盘 80% 的文件到这一步就被淘汰）；</item>
///   <item>同一大小组里，先比「首 64 KB + 尾 64 KB」的哈希 —— 媒体 / 压缩包这类文件头尾基本就能区分；</item>
///   <item>完全一致的候选才算完整 SHA-256，最终按哈希分组。</item>
/// </list>
/// 全程只读，不修改任何文件。
/// </summary>
public static class DuplicateFinder
{
    /// <summary>快哈希读取的块大小（首 / 尾各读这么多）。</summary>
    public const int QuickHashBlockSize = 64 * 1024;

    /// <summary>查找重复文件（后台线程执行）。</summary>
    public static Task<IReadOnlyList<DuplicateGroup>> FindAsync(DiskNode root, long minFileBytes,
        IProgress<DuplicateScanProgress>? progress = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Find(root, minFileBytes, progress, cancellationToken), cancellationToken);

    /// <summary>同步版本（自检直接用）。</summary>
    public static IReadOnlyList<DuplicateGroup> Find(DiskNode root, long minFileBytes,
        IProgress<DuplicateScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var threshold = Math.Max(0, minFileBytes);

        // ---------- 第 1 级：按大小分组 ----------
        var bySize = new Dictionary<long, List<string>>();
        CollectFiles(root, threshold, bySize, cancellationToken);

        var sizeGroups = bySize.Where(static pair => pair.Value.Count >= 2).ToList();
        progress?.Report(new DuplicateScanProgress("按大小初筛", sizeGroups.Count, sizeGroups.Count));

        // ---------- 第 2 级：首尾快哈希 ----------
        var quickCandidates = new List<(long Size, string QuickHash, List<string> Paths)>();
        var quickTotal = sizeGroups.Count;
        var quickCurrent = 0;

        foreach (var (size, paths) in sizeGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            quickCurrent++;

            var byQuick = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var quick = TryComputeQuickHash(path);
                if (quick is null) continue;
                if (!byQuick.TryGetValue(quick, out var list)) byQuick[quick] = list = new List<string>();
                list.Add(path);
            }

            foreach (var (quick, sameQuick) in byQuick)
                if (sameQuick.Count >= 2) quickCandidates.Add((size, quick, sameQuick));

            progress?.Report(new DuplicateScanProgress("首尾快哈希", quickCurrent, quickTotal));
        }

        // ---------- 第 3 级：完整 SHA-256 ----------
        var result = new List<DuplicateGroup>();
        var fullTotal = quickCandidates.Count;
        var fullCurrent = 0;

        foreach (var (size, _, paths) in quickCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fullCurrent++;

            var byHash = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hash = TryComputeFullHash(path);
                if (hash is null) continue;
                if (!byHash.TryGetValue(hash, out var list)) byHash[hash] = list = new List<string>();
                list.Add(path);
            }

            foreach (var (hash, sameHash) in byHash)
            {
                if (sameHash.Count < 2) continue;
                var entries = sameHash
                    .Select(path => new DiskFileEntry(path, size, SafeLastWrite(path)))
                    .OrderBy(static entry => entry.FullPath, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result.Add(new DuplicateGroup(hash, size, entries));
            }

            progress?.Report(new DuplicateScanProgress("完整哈希校验", fullCurrent, fullTotal));
        }

        // 浪费空间最多的排前面（用户要先看值钱的）
        result.Sort(static (a, b) => b.WastedBytes.CompareTo(a.WastedBytes));
        return result;
    }

    /// <summary>递归收集所有不小于阈值的大小 → 文件列表（只收集「有可能重复」的，即大小至少出现两次的）。</summary>
    private static void CollectFiles(DiskNode node, long minFileBytes, Dictionary<long, List<string>> bySize,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (node.Children is null)
        {
            // 叶子若不是文件夹就是文件
            if (!node.IsDirectory && node.SizeBytes >= minFileBytes && node.SizeBytes > 0)
            {
                if (!bySize.TryGetValue(node.SizeBytes, out var list))
                    bySize[node.SizeBytes] = list = new List<string>();
                list.Add(node.FullPath);
            }
            return;
        }

        foreach (var child in node.Children) CollectFiles(child, minFileBytes, bySize, cancellationToken);
    }

    /// <summary>首 64 KB + 尾 64 KB 的 SHA-256（读不到返回 null）。</summary>
    public static string? TryComputeQuickHash(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096,
                FileOptions.SequentialScan);
            using var sha = SHA256.Create();

            var buffer = new byte[QuickHashBlockSize];
            var read = ReadBlock(stream, buffer);
            sha.TransformBlock(buffer, 0, read, null, 0);

            if (stream.Length > QuickHashBlockSize)
            {
                var tailOffset = Math.Max(QuickHashBlockSize, stream.Length - QuickHashBlockSize);
                stream.Seek(tailOffset, SeekOrigin.Begin);
                read = ReadBlock(stream, buffer);
                sha.TransformBlock(buffer, 0, read, null, 0);
            }

            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash!);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>完整 SHA-256（读不到返回 null）。</summary>
    public static string? TryComputeFullHash(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024,
                FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch
        {
            return null;
        }
    }

    private static int ReadBlock(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    private static DateTime SafeLastWrite(string path)
    {
        try { return File.GetLastWriteTime(path); }
        catch { return default; }
    }

    /// <summary>
    /// 纯逻辑版（自检用，不碰磁盘）：把「大小 → 快哈希」两级分组结果直接换算成重复组。
    /// </summary>
    public static IReadOnlyList<DuplicateGroup> GroupBySizeAndQuickHash(
        IEnumerable<(string Path, long Size, string QuickHash)> files)
    {
        var result = new List<DuplicateGroup>();
        var bySize = files.Where(static f => f.Size > 0).GroupBy(static f => f.Size);

        foreach (var sizeGroup in bySize)
        {
            if (sizeGroup.Count() < 2) continue;
            foreach (var quickGroup in sizeGroup.GroupBy(static f => f.QuickHash, StringComparer.Ordinal))
            {
                if (quickGroup.Count() < 2) continue;
                var entries = quickGroup
                    .Select(f => new DiskFileEntry(f.Path, f.Size, default))
                    .OrderBy(static e => e.FullPath, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result.Add(new DuplicateGroup(quickGroup.Key, sizeGroup.Key, entries));
            }
        }

        result.Sort(static (a, b) => b.WastedBytes.CompareTo(a.WastedBytes));
        return result;
    }
}
