using System.Text.Json.Serialization;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Storage;

namespace YuLiangToolkit.Tools.AppDataCleaner.Models;

/// <summary>AppData 的三大根目录。</summary>
public enum AppDataRootKind
{
    /// <summary><c>%LOCALAPPDATA%</c>（本机缓存 / 应用数据，最常见）。</summary>
    Local,

    /// <summary><c>%APPDATA%</c>（漫游配置，常包含账号 / 设置）。</summary>
    Roaming,

    /// <summary><c>%USERPROFILE%\AppData\LocalLow</c>（低权限应用数据）。</summary>
    LocalLow,
}

/// <summary>清理风险等级。</summary>
public enum AppDataRiskLevel
{
    /// <summary>没识别出来，建议先 AI 分析或不要动。</summary>
    Unknown = 0,

    /// <summary>可安全清理（纯缓存 / 临时文件）。</summary>
    Safe = 1,

    /// <summary>可能含用户数据，清理前先确认。</summary>
    Caution = 2,

    /// <summary>不建议删除（账号 / 存档 / 聊天记录等）。</summary>
    Danger = 3,

    /// <summary>系统 / 平台目录，工具禁止删除。</summary>
    Protected = 4,
}

/// <summary>风险等级的显示文案 / 解析（纯数据）。</summary>
public static class AppDataRiskLevels
{
    /// <summary>风险等级 → 配置 / AI 输出用的英文键。</summary>
    public static string ToKey(AppDataRiskLevel level) => level switch
    {
        AppDataRiskLevel.Safe => "safe",
        AppDataRiskLevel.Caution => "caution",
        AppDataRiskLevel.Danger => "danger",
        AppDataRiskLevel.Protected => "protected",
        _ => "unknown",
    };

    /// <summary>解析英文键（认不出 = Unknown）。</summary>
    public static AppDataRiskLevel FromKey(string? key) => (key ?? "").Trim().ToLowerInvariant() switch
    {
        "safe" or "安全" => AppDataRiskLevel.Safe,
        "caution" or "谨慎" or "warning" => AppDataRiskLevel.Caution,
        "danger" or "危险" or "risky" => AppDataRiskLevel.Danger,
        "protected" or "protected-system" or "系统" => AppDataRiskLevel.Protected,
        _ => AppDataRiskLevel.Unknown,
    };

    /// <summary>中文标签。</summary>
    public static string Label(AppDataRiskLevel level) => level switch
    {
        AppDataRiskLevel.Safe => "可清理",
        AppDataRiskLevel.Caution => "谨慎",
        AppDataRiskLevel.Danger => "不建议删",
        AppDataRiskLevel.Protected => "系统保护",
        _ => "未知",
    };
}

/// <summary>规则引擎给出的初判（AI 分析前的兜底 / 给 AI 的参考）。</summary>
public sealed record AppDataClassification(AppDataRiskLevel Level, string Reason, string SuggestedAction);

/// <summary>AI / 规则对单个文件或文件夹的分析结果。</summary>
public sealed class AppDataAnalysis
{
    /// <summary>风险键：safe / caution / danger / protected / unknown。</summary>
    public string Risk { get; set; } = "unknown";

    /// <summary>一句话结论（例如「Chrome 的缓存目录」）。</summary>
    public string Title { get; set; } = "";

    /// <summary>详细说明（为什么能删 / 为什么不能删）。</summary>
    public string Summary { get; set; } = "";

    /// <summary>建议动作（可以清理 / 先备份 / 不要删除）。</summary>
    public string Recommendation { get; set; } = "";

    /// <summary>置信度 0 ~ 100。</summary>
    public int Confidence { get; set; }

    /// <summary>分析来源：ai / heuristic。</summary>
    public string Source { get; set; } = "ai";

    /// <summary>使用的模型名（规则兜底时为空）。</summary>
    public string Model { get; set; } = "";

    /// <summary>分析时是否用了联网搜索。</summary>
    public bool SearchedWeb { get; set; }

    /// <summary>分析时间（本地时间）。</summary>
    public DateTime AnalyzedAt { get; set; }

    /// <summary>分析时目标的最后修改时间 ticks（用来判断文件夹后来有没有变）。</summary>
    public long TargetLastWriteTicks { get; set; }

    /// <summary>风险枚举（不落盘）。</summary>
    [JsonIgnore]
    public AppDataRiskLevel Level => AppDataRiskLevels.FromKey(Risk);

    /// <summary>风险中文标签（不落盘）。</summary>
    [JsonIgnore]
    public string RiskLabel => AppDataRiskLevels.Label(Level);

    /// <summary>置信度文案。</summary>
    [JsonIgnore]
    public string ConfidenceText => Confidence > 0 ? $"{Math.Clamp(Confidence, 0, 100)}%" : "—";

    /// <summary>分析时间文案。</summary>
    [JsonIgnore]
    public string AnalyzedAtText => AnalyzedAt == default ? "" : AnalyzedAt.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>分析记录的落盘形态（按完整路径保存，文件 / 文件夹被删除后自动清理）。</summary>
public sealed class AppDataAnalysisRecord
{
    /// <summary>完整路径（键）。</summary>
    public string Path { get; set; } = "";

    /// <summary>名字（只用于人眼查看）。</summary>
    public string Name { get; set; } = "";

    /// <summary>所属根（local / roaming / locallow）。</summary>
    public string Root { get; set; } = "";

    /// <summary>风险键。</summary>
    public string Risk { get; set; } = "unknown";

    /// <summary>一句话结论。</summary>
    public string Title { get; set; } = "";

    /// <summary>详细说明。</summary>
    public string Summary { get; set; } = "";

    /// <summary>建议动作。</summary>
    public string Recommendation { get; set; } = "";

    /// <summary>置信度。</summary>
    public int Confidence { get; set; }

    /// <summary>分析来源。</summary>
    public string Source { get; set; } = "ai";

    /// <summary>模型名。</summary>
    public string Model { get; set; } = "";

    /// <summary>是否联网搜索过。</summary>
    public bool SearchedWeb { get; set; }

    /// <summary>分析时间。</summary>
    public DateTime AnalyzedAt { get; set; }

    /// <summary>分析时目标最后修改时间 ticks。</summary>
    public long TargetLastWriteTicks { get; set; }

    /// <summary>从界面分析结果生成落盘记录。</summary>
    public static AppDataAnalysisRecord From(string path, string name, string root, AppDataAnalysis analysis) => new()
    {
        Path = path,
        Name = name,
        Root = root,
        Risk = analysis.Risk,
        Title = analysis.Title,
        Summary = analysis.Summary,
        Recommendation = analysis.Recommendation,
        Confidence = analysis.Confidence,
        Source = analysis.Source,
        Model = analysis.Model,
        SearchedWeb = analysis.SearchedWeb,
        AnalyzedAt = analysis.AnalyzedAt,
        TargetLastWriteTicks = analysis.TargetLastWriteTicks,
    };

    /// <summary>转成界面用的分析对象。</summary>
    public AppDataAnalysis ToAnalysis() => new()
    {
        Risk = Risk,
        Title = Title,
        Summary = Summary,
        Recommendation = Recommendation,
        Confidence = Confidence,
        Source = Source,
        Model = Model,
        SearchedWeb = SearchedWeb,
        AnalyzedAt = AnalyzedAt,
        TargetLastWriteTicks = TargetLastWriteTicks,
    };
}

/// <summary>分析库文件根对象。</summary>
public sealed class AppDataAnalysisFile
{
    /// <summary>格式版本。</summary>
    public int Version { get; set; } = 1;

    /// <summary>全部记录。</summary>
    public List<AppDataAnalysisRecord> Items { get; set; } = new();
}

/// <summary>
/// 列表里的一行：一个 AppData 顶层的文件或文件夹。
/// 所有显示文案都是计算属性，分析结果 / 勾选 / 筛选变化时发通知。
/// </summary>
public sealed class AppDataItem : ObservableObject
{
    private bool _isSelected;
    private AppDataAnalysis? _analysis;

    public AppDataItem(string path, string name, AppDataRootKind rootKind, bool isDirectory,
        long sizeBytes, DateTime lastWriteTime, bool isSizeEstimate, string appName, string publisher,
        AppDataClassification classification, bool isSizeUnknown = false)
    {
        Path = path;
        Name = name;
        RootKind = rootKind;
        IsDirectory = isDirectory;
        SizeBytes = sizeBytes;
        LastWriteTime = lastWriteTime;
        IsSizeEstimate = isSizeEstimate;
        IsSizeUnknown = isSizeUnknown;
        AppName = appName;
        Publisher = publisher;
        Classification = classification;
    }

    /// <summary>完整路径。</summary>
    public string Path { get; }

    /// <summary>显示名（顶层文件夹 / 文件名）。</summary>
    public string Name { get; }

    /// <summary>所属根。</summary>
    public AppDataRootKind RootKind { get; }

    /// <summary>是文件夹还是文件。</summary>
    public bool IsDirectory { get; }

    /// <summary>大小（字节；文件夹为递归统计，超出上限时是估算值）。</summary>
    public long SizeBytes { get; }

    /// <summary>大小是否为「超过统计上限」的估算值。</summary>
    public bool IsSizeEstimate { get; }

    /// <summary>大小是否未知（系统保护目录不统计，避免扫描卡在 Windows 大目录上）。</summary>
    public bool IsSizeUnknown { get; }

    /// <summary>最后修改时间。</summary>
    public DateTime LastWriteTime { get; }

    /// <summary>注册表匹配到的应用名（没有匹配为空）。</summary>
    public string AppName { get; }

    /// <summary>发布者（没有匹配为空）。</summary>
    public string Publisher { get; }

    /// <summary>规则引擎初判。</summary>
    public AppDataClassification Classification { get; }

    /// <summary>是否勾选（用于批量分析 / 删除）。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>AI / 规则分析结果；null = 未分析。</summary>
    public AppDataAnalysis? Analysis
    {
        get => _analysis;
        set
        {
            if (!Set(ref _analysis, value)) return;
            OnPropertyChanged(nameof(HasAnalysis));
            OnPropertyChanged(nameof(RiskKey));
            OnPropertyChanged(nameof(RiskLabel));
            OnPropertyChanged(nameof(RiskBrushKey));
            OnPropertyChanged(nameof(AnalysisTitle));
            OnPropertyChanged(nameof(AnalysisSummary));
            OnPropertyChanged(nameof(AnalysisRecommendation));
            OnPropertyChanged(nameof(AnalysisMetaText));
            OnPropertyChanged(nameof(IsAnalysisStale));
        }
    }

    /// <summary>是否已有分析结果。</summary>
    public bool HasAnalysis => _analysis is not null;

    /// <summary>风险键（XAML DataTrigger 用）。</summary>
    public string RiskKey => _analysis?.Risk ?? AppDataRiskLevels.ToKey(Classification.Level);

    /// <summary>风险中文标签。</summary>
    public string RiskLabel => _analysis?.RiskLabel ?? AppDataRiskLevels.Label(Classification.Level);

    /// <summary>风险颜色键（XAML 里按这个换成主题画刷）。</summary>
    public string RiskBrushKey => RiskKey switch
    {
        "safe" => "SuccessBrush",
        "danger" or "protected" => "DangerBrush",
        "caution" => "AccentBrush",
        _ => "TextSecondaryBrush",
    };

    /// <summary>AI 给的标题 / 规则初判原因。</summary>
    public string AnalysisTitle => _analysis?.Title ?? Classification.Reason;

    /// <summary>AI 说明。</summary>
    public string AnalysisSummary => _analysis?.Summary ?? "";

    /// <summary>AI 建议。</summary>
    public string AnalysisRecommendation => _analysis?.Recommendation ?? Classification.SuggestedAction;

    /// <summary>分析元信息（来源 / 置信度 / 时间）。</summary>
    public string AnalysisMetaText
    {
        get
        {
            if (_analysis is null) return "还没有 AI 分析结果，可以勾选后点「AI 分析选中项」。";
            var source = _analysis.Source == "heuristic" ? "规则估算" : "AI 分析";
            var model = string.IsNullOrWhiteSpace(_analysis.Model) ? "" : " · " + _analysis.Model;
            var web = _analysis.SearchedWeb ? " · 已联网搜索" : "";
            var time = _analysis.AnalyzedAt == default ? "" : " · " + _analysis.AnalyzedAtText;
            return $"{source} · 置信度 {_analysis.ConfidenceText}{model}{web}{time}";
        }
    }

    /// <summary>分析之后目标又被修改过（建议重新分析）。</summary>
    public bool IsAnalysisStale => _analysis is { TargetLastWriteTicks: > 0 } &&
                                   _analysis.TargetLastWriteTicks != LastWriteTime.Ticks;

    /// <summary>所属根的中文名。</summary>
    public string RootLabel => RootKind switch
    {
        AppDataRootKind.Roaming => "Roaming",
        AppDataRootKind.LocalLow => "LocalLow",
        _ => "Local",
    };

    /// <summary>列表图标。</summary>
    public string KindIcon => IsDirectory ? "📁" : "📄";

    /// <summary>大小文案（估算时带 ~；系统保护目录显示 —）。</summary>
    public string SizeText => IsSizeUnknown ? "—" : (IsSizeEstimate ? "~" : "") + FileSize.Format(SizeBytes);

    /// <summary>最后修改时间文案。</summary>
    public string ModifiedText => LastWriteTime == default ? "—" : LastWriteTime.ToString("yyyy-MM-dd HH:mm");

    /// <summary>匹配到的应用文案。</summary>
    public string AppMatchText => string.IsNullOrWhiteSpace(AppName)
        ? "未匹配到已安装应用"
        : (string.IsNullOrWhiteSpace(Publisher) ? AppName : $"{AppName} · {Publisher}");

    /// <summary>是否系统保护（不可删除）。</summary>
    public bool IsProtected => Classification.Level == AppDataRiskLevel.Protected;
}
