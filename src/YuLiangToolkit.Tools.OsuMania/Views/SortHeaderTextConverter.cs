using System.Globalization;
using System.Windows.Data;

namespace YuLiangToolkit.Tools.OsuMania.Views;

/// <summary>
/// 结果表表头文字：当前排序列后面追加 ↑ / ↓；其它列保持原标题。
/// 绑定顺序为「列名（Button.Tag）、当前排序列、是否逆序」。
/// </summary>
public sealed class SortHeaderTextConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[0] is not string title) return "";

        bool active = values[1] is string current
            && string.Equals(current, title, StringComparison.Ordinal);
        if (!active) return title;

        return title + (values[2] is true ? " ↓" : " ↑");
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
