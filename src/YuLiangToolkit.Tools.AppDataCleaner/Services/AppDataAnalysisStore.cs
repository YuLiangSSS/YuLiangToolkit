using System.IO;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Tools.AppDataCleaner.Models;

namespace YuLiangToolkit.Tools.AppDataCleaner.Services;

/// <summary>
/// AI 分析结果的持久化库（<c>Data\appdata-cleaner\analysis.json</c>）。
///
/// <para><b>保留规则</b>：按完整路径保存。只要用户没有删除对应的文件 / 文件夹，记录就一直保留；
/// 加载 / 保存时会把已经不存在的路径自动清掉（用户手动删了、或本工具清理了）。</para>
/// </summary>
public sealed class AppDataAnalysisStore
{
    /// <summary>文件名。</summary>
    public const string FileName = "analysis.json";

    private readonly object _gate = new();
    private readonly string _filePath;

    /// <summary>创建默认位置的存储（<c>Data\appdata-cleaner\analysis.json</c>）。</summary>
    public AppDataAnalysisStore() : this(Path.Combine(AppPaths.ToolDataDir(AppDataCleanerConfig.ToolId), FileName))
    {
    }

    /// <summary>自检可指定临时文件路径。</summary>
    public AppDataAnalysisStore(string filePath)
    {
        _filePath = filePath;
    }

    /// <summary>库文件完整路径。</summary>
    public string FilePath => _filePath;

    /// <summary>读取全部记录（坏文件自动备份并返回空）。</summary>
    public Dictionary<string, AppDataAnalysisRecord> Load()
    {
        lock (_gate)
        {
            var file = JsonFileStore.Read<AppDataAnalysisFile>(_filePath);
            var result = new Dictionary<string, AppDataAnalysisRecord>(StringComparer.OrdinalIgnoreCase);
            if (file?.Items is null) return result;
            foreach (var record in file.Items)
            {
                if (string.IsNullOrWhiteSpace(record.Path)) continue;
                result[record.Path] = record;
            }
            return result;
        }
    }

    /// <summary>
    /// 把已有分析结果套到扫描列表上，并清理「目标已经不存在」的记录。
    /// 返回清理掉的记录数。
    /// </summary>
    public int ApplyToItems(IList<AppDataItem> items)
    {
        lock (_gate)
        {
            var records = LoadUnsafe();
            var removed = PruneMissingUnsafe(records);
            foreach (var item in items)
            {
                if (records.TryGetValue(item.Path, out var record))
                    item.Analysis = record.ToAnalysis();
            }
            if (removed > 0) SaveUnsafe(records);
            return removed;
        }
    }

    /// <summary>保存 / 更新若干条分析记录（按路径覆盖）。</summary>
    public void Upsert(IEnumerable<AppDataItem> items)
    {
        lock (_gate)
        {
            var records = LoadUnsafe();
            PruneMissingUnsafe(records);
            foreach (var item in items)
            {
                if (item.Analysis is not { } analysis) continue;
                records[item.Path] = AppDataAnalysisRecord.From(item.Path, item.Name, item.RootLabel, analysis);
            }
            SaveUnsafe(records);
        }
    }

    /// <summary>删除若干条记录（本工具清理掉文件 / 文件夹后调用）。</summary>
    public void Remove(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            var records = LoadUnsafe();
            var changed = false;
            foreach (var path in paths)
            {
                if (records.Remove(path)) changed = true;
            }
            if (changed) SaveUnsafe(records);
        }
    }

    /// <summary>当前记录数（界面摘要用；会先清理不存在的路径）。</summary>
    public int Count()
    {
        lock (_gate)
        {
            var records = LoadUnsafe();
            var removed = PruneMissingUnsafe(records);
            if (removed > 0) SaveUnsafe(records);
            return records.Count;
        }
    }

    private Dictionary<string, AppDataAnalysisRecord> LoadUnsafe()
    {
        var file = JsonFileStore.Read<AppDataAnalysisFile>(_filePath);
        var result = new Dictionary<string, AppDataAnalysisRecord>(StringComparer.OrdinalIgnoreCase);
        if (file?.Items is null) return result;
        foreach (var record in file.Items)
        {
            if (!string.IsNullOrWhiteSpace(record.Path)) result[record.Path] = record;
        }
        return result;
    }

    private static int PruneMissingUnsafe(Dictionary<string, AppDataAnalysisRecord> records)
    {
        var missing = records.Keys.Where(path => !File.Exists(path) && !Directory.Exists(path)).ToList();
        foreach (var path in missing) records.Remove(path);
        return missing.Count;
    }

    private void SaveUnsafe(Dictionary<string, AppDataAnalysisRecord> records)
    {
        JsonFileStore.Write(_filePath, new AppDataAnalysisFile
        {
            Items = records.Values.OrderBy(record => record.Path, StringComparer.OrdinalIgnoreCase).ToList(),
        });
    }
}
