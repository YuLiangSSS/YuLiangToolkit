using System.Collections;

namespace YuLiangToolkit.Tools.OsuMania.ViewModels;

/// <summary>
/// 「osu! 等级计算器」结果表的列排序规则。
///
/// <para>数值列按真实数值比较（不会出现 10 排在 2 前面），文本列按当前区域设置忽略大小写排序；
/// 加载失败 / 暂无值的行在**正序和逆序时都固定排最后**，不会因为切换方向跑到最上面。
/// 同值时按完整文件路径兜底，排序结果稳定。</para>
/// </summary>
public static class LevelRowSorter
{
    public const string LevelColumn = "Level";
    public const string StarRatingColumn = "StarRating";
    public const string OdColumn = "OD";
    public const string KeyCountColumn = "Key数";
    public const string TitleColumn = "Title";
    public const string DifficultyColumn = "Difficulty";
    public const string ArtistColumn = "Artist";
    public const string CreatorColumn = "Creator";
    public const string StatusColumn = "状态";

    /// <summary>这个表头是不是支持排序的列。</summary>
    public static bool IsColumn(string? column) => column is
        LevelColumn or StarRatingColumn or OdColumn or KeyCountColumn or
        TitleColumn or DifficultyColumn or ArtistColumn or CreatorColumn or StatusColumn;

    /// <summary>
    /// 计算点击一次表头后的排序状态：换列时从正序开始，同一列再点则正序 / 逆序切换。
    /// </summary>
    public static (string Column, bool Descending) NextState(
        string? currentColumn, bool currentDescending, string requestedColumn)
    {
        if (!IsColumn(requestedColumn))
        {
            throw new ArgumentOutOfRangeException(nameof(requestedColumn), requestedColumn, "不是可排序的列。");
        }

        return string.Equals(currentColumn, requestedColumn, StringComparison.Ordinal)
            ? (requestedColumn, !currentDescending)
            : (requestedColumn, false);
    }

    /// <summary>按指定列比较两行；<paramref name="descending"/> 为 true 时反转有值项的顺序。</summary>
    public static int Compare(LevelRowItem? x, LevelRowItem? y, string column, bool descending)
    {
        if (!IsColumn(column))
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, "不是可排序的列。");
        }

        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return 1;
        if (y is null) return -1;

        // 加载失败的行先于方向判断：无论按哪一列、正序还是逆序，都固定在最后。
        if (x.IsFailed != y.IsFailed) return x.IsFailed ? 1 : -1;

        // 「没有值」也先于方向判断：算不出数值的行同样固定最后，不被逆序翻到最上面。
        int missing = CompareMissing(x, y, column);
        if (missing != 0) return missing;

        int result = column switch
        {
            LevelColumn => x.LevelValue.CompareTo(y.LevelValue),
            StarRatingColumn => x.StarRatingValue.CompareTo(y.StarRatingValue),
            OdColumn => x.OdValue.CompareTo(y.OdValue),
            KeyCountColumn => x.KeyCountValue.CompareTo(y.KeyCountValue),
            TitleColumn => CompareText(x.Title, y.Title),
            DifficultyColumn => CompareText(x.Difficulty, y.Difficulty),
            ArtistColumn => CompareText(x.Artist, y.Artist),
            CreatorColumn => CompareText(x.Creator, y.Creator),
            StatusColumn => CompareText(x.StatusText, y.StatusText),
            _ => 0,
        };

        if (result != 0) return descending ? -result : result;

        // 同值时用路径做稳定兜底，避免每次刷新（比如重新计算）顺序随机跳。
        return string.Compare(x.FilePath, y.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareMissing(LevelRowItem x, LevelRowItem y, string column)
    {
        bool xMissing = IsMissing(x, column);
        bool yMissing = IsMissing(y, column);
        if (xMissing == yMissing) return 0;
        return xMissing ? 1 : -1;
    }

    private static bool IsMissing(LevelRowItem row, string column) => column switch
    {
        LevelColumn => !double.IsFinite(row.LevelValue),
        StarRatingColumn => !double.IsFinite(row.StarRatingValue),
        OdColumn => !double.IsFinite(row.OdValue),
        KeyCountColumn => row.KeyCountValue <= 0,
        TitleColumn => string.IsNullOrWhiteSpace(row.Title),
        DifficultyColumn => string.IsNullOrWhiteSpace(row.Difficulty),
        ArtistColumn => string.IsNullOrWhiteSpace(row.Artist),
        CreatorColumn => string.IsNullOrWhiteSpace(row.Creator),
        StatusColumn => false,
        _ => true,
    };

    private static int CompareText(string? x, string? y)
        => StringComparer.CurrentCultureIgnoreCase.Compare(x ?? "", y ?? "");
}

/// <summary><see cref="System.Windows.Data.ListCollectionView.CustomSort"/> 用的适配器。</summary>
public sealed class LevelRowComparer : IComparer
{
    private readonly string _column;
    private readonly bool _descending;

    public LevelRowComparer(string column, bool descending)
    {
        _column = column;
        _descending = descending;
    }

    public int Compare(object? x, object? y)
        => LevelRowSorter.Compare(x as LevelRowItem, y as LevelRowItem, _column, _descending);
}
