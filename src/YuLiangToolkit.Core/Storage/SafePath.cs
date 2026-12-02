namespace YuLiangToolkit.Core.Storage;

/// <summary>
/// 相对路径越界防护（Data / Cache / 配置导入共用一套规则）：
/// <list type="bullet">
///   <item>只接受相对路径，拒绝盘符、根目录、UNC；</item>
///   <item>拒绝通过 <c>..</c> 跳出指定根目录；</item>
///   <item>比较时统一转成绝对路径，Windows 下忽略大小写。</item>
/// </list>
///
/// <para>这是安全边界而不是普通字符串工具：所有「把外部输入当相对路径拼到本地根目录」的地方
/// 都应调用 <see cref="ResolveUnder"/> / <see cref="IsUnder"/>，不要各自复制一份 StartsWith 判断。</para>
/// </summary>
public static class SafePath
{
    /// <summary>
    /// 把 <paramref name="relativePath"/> 解析成 <paramref name="root"/> 下的绝对路径；
    /// 路径非法或越界时抛 <see cref="ArgumentException"/>。
    /// </summary>
    /// <param name="root">根目录（可以是相对路径，内部会 GetFullPath）。</param>
    /// <param name="relativePath">待解析的相对路径，允许 <c>/</c> 或 <c>\</c> 分隔。</param>
    /// <param name="scopeName">错误信息里的范围名，例如「数据目录」「缓存目录」。</param>
    public static string ResolveUnder(string root, string relativePath, string scopeName = "数据目录")
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("相对路径不能为空", nameof(relativePath));

        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Trim();
        if (Path.IsPathRooted(normalized))
            throw new ArgumentException($"请使用相对路径（不要带盘符/根目录）：{relativePath}", nameof(relativePath));

        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, normalized));
        if (!IsUnder(rootFull, full))
            throw new ArgumentException($"路径越出{scopeName}（不允许 .. 跳出）：{relativePath}", nameof(relativePath));
        return full;
    }

    /// <summary>
    /// 判断 <paramref name="target"/> 是否严格位于 <paramref name="root"/> 里面（不含根本身）。
    /// 任一路径非法时返回 false（不抛异常，方便导入流程按“拒绝该条目”处理）。
    /// </summary>
    public static bool IsUnder(string root, string target)
    {
        try
        {
            var rootFull = Path.GetFullPath(root);
            var targetFull = Path.GetFullPath(target);
            var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            return targetFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
