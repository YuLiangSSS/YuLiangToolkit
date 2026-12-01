using System.Text.Json;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Tools.AppDataCleaner;
using YuLiangToolkit.Tools.AppDataCleaner.Models;
using YuLiangToolkit.Tools.AppDataCleaner.Services;

namespace YuLiangToolkit.FrameworkSelfCheck;

/// <summary>
/// 「AppData 清理」自检：工具元数据 / 规则分类 / 应用名匹配 / AI 提示词与 JSON 解析 /
/// 分析记录「文件还在就保留、删掉就清理」/ 配置默认值与 JSON 往返。
/// 全部纯逻辑，不扫描真实 AppData、不联网、不删除任何真实文件。
/// </summary>
internal static class AppDataCleanerChecks
{
    private delegate void CheckFn(string name, bool ok, string detail = "");

    public static void Run(Action<string, bool, string> check, Action<string, bool> report)
    {
        _ = report;
        CheckFn C = (name, ok, detail) => check(name, ok, detail);
        var temp = Path.Combine(Path.GetTempPath(), "ylt-appdata-check-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            CheckTool(C);
            CheckRules(C);
            CheckAnalyzer(C);
            CheckStore(C, temp);
            CheckConfig(C);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* 清理失败忽略 */ }
        }
    }

    private static void CheckTool(CheckFn C)
    {
        var tool = new AppDataCleanerTool();
        C("AppData 清理：工具 Id / 名称 / 系统分类 / 标签",
            tool.Id == "appdata-cleaner" && tool.Name == "AppData 清理" && tool.Category == "系统"
            && tool.CategoryPath.SequenceEqual(new[] { "系统" }) && tool.Tags.Contains("AI"));
        C("AppData 清理：实现 IAiTool，设置页能自动列出开关",
            tool.AiFeatureName.Contains("AI") && tool.AiFeatureDescription.Contains("分析"));
    }

    private static void CheckRules(CheckFn C)
    {
        C("规则：Cache 判为可清理", AppDataRules.Classify("Cache", true).Level == AppDataRiskLevel.Safe);
        C("规则：Chrome 判为谨慎（可能含登录状态）", AppDataRules.Classify("Chrome", true).Level == AppDataRiskLevel.Caution);
        C("规则：Saved Games 判为不建议删", AppDataRules.Classify("Saved Games", true).Level == AppDataRiskLevel.Danger);
        C("规则：Microsoft 判为系统保护", AppDataRules.Classify("Microsoft", true).Level == AppDataRiskLevel.Protected);
        C("规则：未知目录判为未知", AppDataRules.Classify("SomeUnknownFolder", true).Level == AppDataRiskLevel.Unknown);
        C("规则：.log 临时文件判为可清理", AppDataRules.Classify("abc.log", false).Level == AppDataRiskLevel.Safe);

        C("应用名匹配：Google → Google Chrome", AppDataRules.MatchScore("Google", "Google Chrome") >= 80);
        C("应用名匹配：完全同名 100 分", AppDataRules.MatchScore("Steam", "Steam") == 100);
        C("应用名匹配：无关名字 0 分", AppDataRules.MatchScore("abcdef", "微信") == 0);
        C("路径边界：LocalAppData 下的路径算 AppData 内",
            AppDataRules.IsInsideAppData(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SomeTestFolder")));
        C("路径边界：Windows 目录不算 AppData 内", !AppDataRules.IsInsideAppData(@"C:\Windows\System32"));
    }

    private static void CheckAnalyzer(CheckFn C)
    {
        var item = MakeItem(@"C:\Users\Test\AppData\Local\SomeCache", "SomeCache", 12 * 1024 * 1024);
        var item2 = MakeItem(@"C:\Users\Test\AppData\Local\UnknownApp", "UnknownApp", 5 * 1024 * 1024);
        var prompt = AppDataAiAnalyzer.BuildPrompt(new[] { item, item2 });
        C("AI 提示词：包含名称 / 路径 / 大小 / 规则结论",
            prompt.Contains("SomeCache") && prompt.Contains("12") && prompt.Contains("rule=")
            && prompt.Contains("UnknownApp"));

        const string json = """
            {"items":[{"id":"0","risk":"safe","title":"缓存目录","summary":"这是可重新生成的缓存","recommendation":"可以清理","confidence":91}]}
            """;
        var parsed = AppDataAiAnalyzer.ParseResponse(json, new[] { item, item2 }, "deepseek-flash", true);
        C("AI 解析：第一项 risk / title / confidence 正确",
            parsed.TryGetValue(item.Path, out var first) && first.Risk == "safe"
            && first.Title == "缓存目录" && first.Confidence == 91 && first.SearchedWeb);
        C("AI 解析：模型漏掉的项用规则兜底（不会没有结果）",
            parsed.TryGetValue(item2.Path, out var second) && second.Source == "heuristic"
            && second.Confidence == 40);
        C("AI 解析：支持 Markdown 代码围栏", AppDataAiAnalyzer.ParseResponse(
            "```json\n{\"items\":[{\"id\":0,\"risk\":\"caution\",\"title\":\"x\"}]}\n```",
            new[] { item }).ContainsKey(item.Path));
    }

    private static void CheckStore(CheckFn C, string temp)
    {
        var dirA = Path.Combine(temp, "KeepApp");
        var dirB = Path.Combine(temp, "DeleteApp");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        var itemA = MakeItem(dirA, "KeepApp", 1024);
        var itemB = MakeItem(dirB, "DeleteApp", 2048);
        itemA.Analysis = new AppDataAnalysis
        {
            Risk = "safe", Title = "缓存", Summary = "说明", Recommendation = "可以清理",
            Confidence = 88, AnalyzedAt = DateTime.Now, TargetLastWriteTicks = itemA.LastWriteTime.Ticks,
        };
        itemB.Analysis = new AppDataAnalysis
        {
            Risk = "caution", Title = "配置", Summary = "说明", Recommendation = "先确认",
            Confidence = 60, AnalyzedAt = DateTime.Now, TargetLastWriteTicks = itemB.LastWriteTime.Ticks,
        };

        var store = new AppDataAnalysisStore(Path.Combine(temp, "analysis.json"));
        store.Upsert(new[] { itemA, itemB });
        C("分析库：写入两项后记录数为 2", store.Count() == 2);

        itemA.Analysis = null;
        itemB.Analysis = null;
        var removed = store.ApplyToItems(new[] { itemA, itemB });
        C("分析库：文件都还在时两项都恢复", removed == 0 && itemA.HasAnalysis && itemB.HasAnalysis);

        Directory.Delete(dirB, true);
        itemA.Analysis = null;
        itemB.Analysis = null;
        removed = store.ApplyToItems(new[] { itemA, itemB });
        C("分析库：删掉一个目录后只清理那一项，另一项仍保留",
            removed == 1 && itemA.HasAnalysis && !itemB.HasAnalysis && store.Count() == 1);
    }

    private static void CheckConfig(CheckFn C)
    {
        var config = new AppDataCleanerConfig();
        C("配置默认值：三个根都扫描 / 最小 1MB / 不自动扫描 / 删除确认",
            config.IncludeLocal && config.IncludeRoaming && config.IncludeLocalLow
            && config.MinSizeMb == 1 && !config.AutoScanOnOpen && config.ConfirmBeforeDelete);
        C("配置默认值：AI 联网搜索默认开，批次 6", config.EnableWebSearch && config.AiBatchSize == 6);
        var json = JsonSerializer.Serialize(config, JsonFileStore.Options);
        var restored = JsonSerializer.Deserialize<AppDataCleanerConfig>(json, JsonFileStore.Options);
        C("配置 JSON 往返：扫描范围 / 批次保留",
            restored is not null && restored.IncludeLocal && restored.AiBatchSize == 6);
    }

    private static AppDataItem MakeItem(string path, string name, long size)
        => new(path, name, AppDataRootKind.Local, true, size, DateTime.Now.AddDays(-1), false,
            "", "", AppDataRules.Classify(name, true));
}
