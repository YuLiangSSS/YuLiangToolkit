namespace YuLiangToolkit.Core.Expressions;

/// <summary>
/// 数学表达式解析器的公共字符扫描层：<see cref="MathExpression.Parser"/> 与
/// <see cref="ExactMathExpression.Parser"/> 共用的「文本 + 位置 + 词法工具」。
///
/// <para><b>只做词法</b>：跳空白、读标识符、整词匹配关键字（<c>mod</c>）、
/// 判断「下一个字符能不能开始一个主表达式」（省略乘号判断）。语法规则（优先级 / 结合性）
/// 仍由两个 Parser 各自实现 —— 它们的求值语义不同（double vs <see cref="Numbers.ExactDecimal"/>）。</para>
///
/// <para><see cref="StartsPrimary"/> 是两个引擎<b>有意不同</b>的地方：double 引擎把字母
/// （<c>2x</c>、<c>2sin(</c>）当隐式乘法；精确引擎遇到字母说明是函数 / 常量 / 变量，
/// 必须留给 double 引擎处理，所以只认数字 / 点 / 左括号。子类按需重写。</para>
/// </summary>
internal abstract class ExpressionScanner(string text)
{
    /// <summary>规范化后的表达式全文。</summary>
    protected readonly string Text = text;

    private readonly int _length = text.Length;

    /// <summary>表达式总长度（探测前瞻字符时用）。</summary>
    protected int Length => _length;

    /// <summary>当前扫描位置。</summary>
    internal int Position { get; set; }

    /// <summary>是否已经扫到末尾。</summary>
    internal bool AtEnd => Position >= _length;

    /// <summary>当前位置的字符（调用方保证先判断 <see cref="AtEnd"/>）。</summary>
    internal char Current => Text[Position];

    /// <summary>跳过空白字符。</summary>
    internal void SkipWhitespace()
    {
        while (Position < _length && char.IsWhiteSpace(Text[Position])) Position++;
    }

    /// <summary>当前位置是不是整词 <paramref name="keyword"/>（忽略大小写，后面不能紧跟标识符字符）。</summary>
    internal bool MatchKeyword(string keyword)
    {
        if (Position + keyword.Length > _length) return false;
        if (string.Compare(Text, Position, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;
        var after = Position + keyword.Length;
        if (after < _length && IsIdentifierPart(Text[after])) return false;
        Position = after;
        return true;
    }

    /// <summary>读一个完整标识符（字母 / 数字 / 下划线 / ∞ 组成，以字母开头）。</summary>
    internal string ReadIdentifier()
    {
        var start = Position;
        while (Position < _length && IsIdentifierPart(Text[Position])) Position++;
        return Text[start..Position];
    }

    /// <summary>标识符的合法首字符。</summary>
    internal static bool IsIdentifierStart(char ch)
        => char.IsLetter(ch) || ch == '_' || ch == '∞';

    /// <summary>标识符的合法后续字符。</summary>
    internal static bool IsIdentifierPart(char ch)
        => char.IsLetterOrDigit(ch) || ch == '_' || ch == '∞';

    /// <summary>
    /// 下一个字符能不能开始一个「主表达式」（用于省略乘号判断，如 <c>2(3)</c>、<c>2x</c>）。
    /// 两个引擎的判定范围有意不同，见类注释。
    /// </summary>
    internal abstract bool StartsPrimary();
}
