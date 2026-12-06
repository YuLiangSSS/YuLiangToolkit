namespace YuLiangToolkit.Tools.PictureViewer;

/// <summary>
/// 连续滚动模式下图片在**跨轴**上的对齐方式（默认居中）：
/// 纵向滚动时跨轴是左右（靠左 / 居中 / 靠右），横向滚动时跨轴是上下（靠上 / 居中 / 靠下）。
///
/// <para>存进配置时用 C# 原名（<c>"Start"</c> / <c>"Center"</c> / <c>"End"</c>），
/// 这样以后即使再加别的方向也不会让老配置错位。</para>
/// </summary>
public enum PictureCrossAlignment
{
    /// <summary>靠阅读轴的起点：纵向 = 靠左，横向 = 靠上。</summary>
    Start = 0,

    /// <summary>居中（默认）。</summary>
    Center = 1,

    /// <summary>靠阅读轴的终点：纵向 = 靠右，横向 = 靠下。</summary>
    End = 2,
}

/// <summary>跨轴对齐的纯逻辑 / 文案工具。</summary>
public static class PictureCrossAlignments
{
    /// <summary>手改坏配置时退回居中。</summary>
    public static PictureCrossAlignment Normalize(PictureCrossAlignment alignment)
        => Enum.IsDefined(typeof(PictureCrossAlignment), alignment)
            ? alignment
            : PictureCrossAlignment.Center;

    /// <summary>跨轴方向是不是水平的（纵向滚动 → 左右；横向滚动 → 上下）。</summary>
    public static bool IsHorizontalAxis(PictureScrollMode mode)
        => !PictureScrollModes.IsHorizontal(PictureScrollModes.Normalize(mode));

    /// <summary>给人看的名字：纵向读法「靠左 / 居中 / 靠右」，横向读法「靠上 / 居中 / 靠下」。</summary>
    public static string Describe(PictureCrossAlignment alignment, PictureScrollMode mode)
    {
        var normalized = Normalize(alignment);
        var horizontalAxis = IsHorizontalAxis(mode);
        return normalized switch
        {
            PictureCrossAlignment.Start => horizontalAxis ? "靠左" : "靠上",
            PictureCrossAlignment.End => horizontalAxis ? "靠右" : "靠下",
            _ => "居中",
        };
    }
}
