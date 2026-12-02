namespace YuLiangToolkit.Tools.Live2D.ViewModels;

/// <summary>
/// 表情组合预设（一键套用）：名字 + 要叠加的表情名单（运行时按名字去 <c>runtime.Expressions</c> 里找）。
/// </summary>
public sealed class ExpressionPresetItem
{
    public ExpressionPresetItem(string name, IReadOnlyList<string> expressionNames)
    {
        Name = name;
        ExpressionNames = expressionNames;
        Hint = expressionNames.Count == 0
            ? name
            : $"{name}：{string.Join(" + ", expressionNames)}";
    }

    /// <summary>按钮上的名字（害羞心动 / 委屈 / 生气 / 屑屑 / 撒娇 / 小恶魔）。</summary>
    public string Name { get; }

    /// <summary>要叠加的表情文件名（不含 <c>.exp3.json</c>）。</summary>
    public IReadOnlyList<string> ExpressionNames { get; }

    /// <summary>鼠标悬停提示（例如「害羞心动：爱心眼 + 脸红 + 前倾」）。</summary>
    public string Hint { get; }

    public override string ToString() => Name;
}
