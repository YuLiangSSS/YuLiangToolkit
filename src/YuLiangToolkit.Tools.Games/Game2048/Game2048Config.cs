using System.Text.Json.Serialization;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Mvvm;

namespace YuLiangToolkit.Tools.Games.Game2048;

/// <summary>
/// 「2048」配置 → <c>Config\game-2048\config.json</c>。
/// 只记该记住的东西：上次玩的模式 / 合并规则、两种模式的最高分。
/// 棋盘本身不落盘，关掉页面再打开就是一局新的（和俄罗斯方块同一取舍）。
/// </summary>
public sealed class Game2048Config : ToolConfig
{
    /// <summary>工具 Id（也是 Data / Config 的文件夹名）。</summary>
    [JsonIgnore]
    public static string ToolId => "game-2048";

    private string _mode = "classic";

    /// <summary>上次选择的模式：<c>classic</c> / <c>items</c>。</summary>
    public string Mode
    {
        get => _mode;
        set => Set(ref _mode, string.Equals(value, "items", StringComparison.OrdinalIgnoreCase) ? "items" : "classic");
    }

    private string _mergeRule = "standard";

    /// <summary>合并规则：<c>standard</c>（单步）/ <c>chain</c>（连锁）。</summary>
    public string MergeRule
    {
        get => _mergeRule;
        set => Set(ref _mergeRule, string.Equals(value, "chain", StringComparison.OrdinalIgnoreCase) ? "chain" : "standard");
    }

    private int _classicBest;

    /// <summary>传统模式最高分。</summary>
    public int ClassicBest
    {
        get => _classicBest;
        set => Set(ref _classicBest, Math.Max(0, value));
    }

    private int _itemsBest;

    /// <summary>道具模式最高分。</summary>
    public int ItemsBest
    {
        get => _itemsBest;
        set => Set(ref _itemsBest, Math.Max(0, value));
    }

    /// <summary>当前模式对应的枚举值。</summary>
    [JsonIgnore]
    public Game2048Mode ModeValue
        => string.Equals(Mode, "items", StringComparison.OrdinalIgnoreCase)
            ? Game2048Mode.Items
            : Game2048Mode.Classic;

    /// <summary>当前合并规则对应的枚举值。</summary>
    [JsonIgnore]
    public Game2048MergeRule MergeRuleValue
        => string.Equals(MergeRule, "chain", StringComparison.OrdinalIgnoreCase)
            ? Game2048MergeRule.Chain
            : Game2048MergeRule.Standard;

    /// <summary>取某个模式的最高分。</summary>
    public int HighScoreFor(Game2048Mode mode)
        => mode == Game2048Mode.Items ? ItemsBest : ClassicBest;

    /// <summary>提交一局分数；返回是否刷新了该模式纪录。</summary>
    public bool SubmitHighScore(Game2048Mode mode, int score)
    {
        var best = HighScoreFor(mode);
        if (score <= best) return false;

        if (mode == Game2048Mode.Items) ItemsBest = score;
        else ClassicBest = score;
        return true;
    }
}
