using System.Globalization;
using System.Windows.Data;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Views;

/// <summary>单个对象 → 只含一个元素的集合（TreeView 只要一个根节点时用）。</summary>
public sealed class SingleItemConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is null ? Array.Empty<object>() : new[] { value };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>占比（0~100）→ 占比条的像素宽度。</summary>
public sealed class RatioWidthConverter : IValueConverter
{
    /// <summary>占比条满格宽度（与 XAML 里的列宽一致）。</summary>
    public const double FullWidth = 56;

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var ratio = value switch
        {
            double d => d,
            float f => f,
            int i => i,
            _ => 0,
        };
        return Math.Clamp(ratio, 0, 100) / 100.0 * FullWidth;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
