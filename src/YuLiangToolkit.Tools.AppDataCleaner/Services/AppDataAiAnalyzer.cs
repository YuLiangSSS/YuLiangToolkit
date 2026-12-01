using System.Globalization;
using System.Text;
using System.Text.Json;
using YuLiangToolkit.Core.AI;
using YuLiangToolkit.Tools.AppDataCleaner.Models;

namespace YuLiangToolkit.Tools.AppDataCleaner.Services;

/// <summary>一次 AI 批量分析的结果。</summary>
public sealed class AppDataAiBatchResult
{
    /// <summary>是否成功（false 时 <see cref="Message"/> 是中文原因）。</summary>
    public bool Ok { get; init; }

    /// <summary>界面提示。</summary>
    public string Message { get; init; } = "";

    /// <summary>按路径索引的分析结果。</summary>
    public IReadOnlyDictionary<string, AppDataAnalysis> Analyses { get; init; } =
        new Dictionary<string, AppDataAnalysis>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// AppData 清理的 AI 分析器：把一批文件 / 文件夹的元数据交给全局 AI，让它判断用途与删除风险。
///
/// <para>联网搜索不是把文件内容上传，而是用文件夹名去搜公开资料（例如「某某文件夹是什么软件」），
/// 再把搜索摘要作为参考交给模型。搜索失败不影响分析。</para>
/// </summary>
public static class AppDataAiAnalyzer
{
    /// <summary>工具 Id（必须和 <see cref="AppDataCleanerTool"/> 一致，用于按工具开关）。</summary>
    public const string ToolId = AppDataCleanerConfig.ToolId;

    /// <summary>系统提示词（自检断言会检查关键词）。</summary>
    public const string SystemPrompt =
        "你是 Windows AppData 清理顾问。用户会给你一批 AppData 顶层的文件 / 文件夹元数据（不会给你文件内容），" +
        "请根据名称、路径、大小、最后修改时间、匹配到的应用和公开搜索摘要，判断每一项是什么、删除风险多大。" +
        "必须只输出 JSON：{\"items\":[{\"id\":\"0\",\"risk\":\"safe|caution|danger|unknown\",\"title\":\"一句话结论\",\"summary\":\"为什么\",\"recommendation\":\"建议动作\",\"confidence\":0-100}]}。" +
        "规则：系统 / 驱动 / 账号 / 浏览器配置 / 聊天记录 / 游戏存档 / 用户文档一律标 danger 或 unknown；纯缓存、临时文件、日志、崩溃转储可以标 safe；" +
        "不确定就标 unknown 并建议先不要删除。不要编造不存在的应用信息；信息不足时明确说不确定。";

    /// <summary>分析一批条目（通常 3 ~ 12 个；调用方负责分批）。</summary>
    public static async Task<AppDataAiBatchResult> AnalyzeBatchAsync(IReadOnlyList<AppDataItem> items,
        AppDataCleanerConfig config, CancellationToken cancellationToken = default)
    {
        if (items.Count == 0) return new AppDataAiBatchResult { Ok = true, Message = "没有需要分析的项。" };
        if (!AiRuntime.IsToolReady(ToolId))
            return new AppDataAiBatchResult
            {
                Ok = false,
                Message = "AI 还不可用：请到主页设置 → AI 设置里启用 AI、填写 API Key，并确认本工具的开关是打开的。",
            };

        var searchContexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (config.EnableWebSearch && AiRuntime.Config.WebSearchEnabled)
        {
            // 最多给前 4 个「规则也认不出」的项搜索，避免一次请求太慢
            foreach (var item in items.Where(item => item.Classification.Level == AppDataRiskLevel.Unknown).Take(4))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var context = await AiWebSearch.BuildContextAsync(
                    $"{item.Name} AppData folder what application", 3, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(context)) searchContexts[item.Path] = context;
            }
        }

        var prompt = BuildPrompt(items, searchContexts);
        var request = new AiChatRequest
        {
            SystemPrompt = SystemPrompt,
            Messages = new[] { AiChatTurn.User(prompt) },
            JsonOutput = true,
            Temperature = 0.2,
            MaxTokens = Math.Clamp(600 + items.Count * 220, 800, 3200),
        };

        var reply = await AiRuntime.ChatAsync(ToolId, request, cancellationToken).ConfigureAwait(false);
        if (!reply.Ok)
            return new AppDataAiBatchResult { Ok = false, Message = "AI 分析失败：" + reply.Error };

        var analyses = ParseResponse(reply.Text, items, reply.Model,
            searchContexts.Count > 0);
        return new AppDataAiBatchResult
        {
            Ok = true,
            Message = $"AI 已分析 {analyses.Count} 项（模型：{(string.IsNullOrWhiteSpace(reply.Model) ? "默认" : reply.Model)}）。",
            Analyses = analyses,
        };
    }

    /// <summary>构造用户提示词（纯函数，自检可测）。</summary>
    public static string BuildPrompt(IReadOnlyList<AppDataItem> items,
        IReadOnlyDictionary<string, string>? searchContexts = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine("请分析下面这些 AppData 项，并按要求输出 JSON。");
        builder.AppendLine("items:");
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            builder.Append("- id=").Append(i)
                .Append("；name=").Append(item.Name)
                .Append("；root=").Append(item.RootLabel)
                .Append("；kind=").Append(item.IsDirectory ? "folder" : "file")
                .Append("；size=").Append((item.SizeBytes / 1024d / 1024d).ToString("0.##", CultureInfo.InvariantCulture)).Append(" MB")
                .Append("；lastWrite=").Append(item.LastWriteTime == default ? "unknown" : item.LastWriteTime.ToString("yyyy-MM-dd HH:mm"))
                .Append("；matchedApp=").Append(string.IsNullOrWhiteSpace(item.AppName) ? "unknown" : item.AppName)
                .Append("；rule=").Append(AppDataRiskLevels.ToKey(item.Classification.Level))
                .Append("；ruleReason=").Append(item.Classification.Reason)
                .AppendLine();
        }

        if (searchContexts is { Count: > 0 })
        {
            builder.AppendLine();
            builder.AppendLine("联网搜索摘要（只作为参考，可能不准确）：");
            foreach (var pair in searchContexts)
            {
                var item = items.FirstOrDefault(i => string.Equals(i.Path, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (item is null) continue;
                builder.Append("[").Append(item.Name).AppendLine("]");
                builder.AppendLine(pair.Value);
            }
        }

        builder.AppendLine();
        builder.AppendLine("只输出 JSON，不要 Markdown 代码围栏，不要额外解释。");
        return builder.ToString();
    }

    /// <summary>
    /// 解析模型返回的 JSON。容忍 ```json 围栏 / 外面包一层对象 / 字段缺失；
    /// 没有返回的项用本地规则兜底，保证每项都有结果。
    /// </summary>
    public static IReadOnlyDictionary<string, AppDataAnalysis> ParseResponse(string? responseText,
        IReadOnlyList<AppDataItem> items, string model = "", bool searchedWeb = false)
    {
        var result = new Dictionary<string, AppDataAnalysis>(StringComparer.OrdinalIgnoreCase);
        var json = ExtractJson(responseText);
        JsonDocument? document = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(json))
            {
                document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            }
        }
        catch (JsonException)
        {
            document = null;
        }

        if (document is not null)
        {
            using (document)
            {
                var array = FindItemsArray(document.RootElement);
                if (array is { } arrayElement)
                {
                    var elements = arrayElement.ValueKind == JsonValueKind.Array
                        ? arrayElement.EnumerateArray().ToList()
                        : new List<JsonElement> { arrayElement };
                    for (var index = 0; index < elements.Count; index++)
                    {
                        var element = elements[index];
                        var id = ReadId(element, index);
                        var item = ResolveItem(items, id, index);
                        if (item is not null)
                            result[item.Path] = ReadAnalysis(element, model, searchedWeb, item);
                    }
                }
            }
        }

        // 模型漏掉的项：用本地规则兜底，保证界面每一项都有结论
        foreach (var item in items)
        {
            if (!result.ContainsKey(item.Path)) result[item.Path] = Fallback(item, model);
        }
        return result;
    }

    private static JsonElement? FindItemsArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "items", "analyses", "results", "data" })
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array) return value;
        }
        return root;
    }

    private static AppDataAnalysis ReadAnalysis(JsonElement element, string model, bool searchedWeb, AppDataItem item)
    {
        string ReadString(string name)
            => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";

        var confidence = 50;
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("confidence", out var confidenceElement))
        {
            if (confidenceElement.ValueKind == JsonValueKind.Number && confidenceElement.TryGetInt32(out var number))
                confidence = Math.Clamp(number, 0, 100);
            else if (confidenceElement.ValueKind == JsonValueKind.String &&
                     int.TryParse(confidenceElement.GetString(), out var parsed))
                confidence = Math.Clamp(parsed, 0, 100);
        }

        return new AppDataAnalysis
        {
            Risk = AppDataRiskLevels.ToKey(AppDataRiskLevels.FromKey(ReadString("risk"))),
            Title = ReadString("title"),
            Summary = ReadString("summary"),
            Recommendation = ReadString("recommendation"),
            Confidence = confidence,
            Source = "ai",
            Model = model,
            SearchedWeb = searchedWeb,
            AnalyzedAt = DateTime.Now,
            TargetLastWriteTicks = item.LastWriteTime.Ticks,
        };
    }

    private static AppDataAnalysis Fallback(AppDataItem item, string model) => new()
    {
        Risk = AppDataRiskLevels.ToKey(item.Classification.Level),
        Title = item.Classification.Reason,
        Summary = "AI 没有返回这一项的分析，以下结论来自本地规则，仅供参考。",
        Recommendation = item.Classification.SuggestedAction,
        Confidence = 40,
        Source = "heuristic",
        Model = model,
        AnalyzedAt = DateTime.Now,
        TargetLastWriteTicks = item.LastWriteTime.Ticks,
    };

    private static string ReadId(JsonElement element, int index)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("id", out var id))
        {
            return id.ValueKind switch
            {
                JsonValueKind.String => id.GetString() ?? index.ToString(CultureInfo.InvariantCulture),
                JsonValueKind.Number when id.TryGetInt32(out var number) => number.ToString(CultureInfo.InvariantCulture),
                _ => index.ToString(CultureInfo.InvariantCulture),
            };
        }
        return index.ToString(CultureInfo.InvariantCulture);
    }

    private static AppDataItem? ResolveItem(IReadOnlyList<AppDataItem> items, string id, int index)
    {
        if (int.TryParse(id, out var number) && number >= 0 && number < items.Count) return items[number];
        return index >= 0 && index < items.Count ? items[index] : null;
    }

    private static string ExtractJson(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = value.IndexOf('\n');
            if (firstLine >= 0) value = value[(firstLine + 1)..];
            var fenceEnd = value.LastIndexOf("```", StringComparison.Ordinal);
            if (fenceEnd >= 0) value = value[..fenceEnd];
            value = value.Trim();
        }

        var start = value.IndexOfAny(new[] { '{', '[' });
        if (start < 0) return "";
        var endBrace = value.LastIndexOf('}');
        var endBracket = value.LastIndexOf(']');
        var end = Math.Max(endBrace, endBracket);
        return end > start ? value[start..(end + 1)] : value[start..];
    }
}
