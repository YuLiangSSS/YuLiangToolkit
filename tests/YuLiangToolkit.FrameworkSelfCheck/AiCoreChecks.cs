using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using YuLiangToolkit.Core.AI;
using YuLiangToolkit.Core.Tools;

namespace YuLiangToolkit.FrameworkSelfCheck;

/// <summary>
/// 全局 AI 底座的自检：配置默认值 / 工具开关 / 思考强度映射 / OpenAI 兼容请求体 / 响应解析 /
/// HTTP 错误翻译 / DPAPI / 联网搜索结果解析 / AiRuntime 的 Provider 扩展点。
/// 全部纯逻辑或假 handler，**不联网、不写真实 Data/Config**。
/// </summary>
internal static class AiCoreChecks
{
    private delegate void CheckFn(string name, bool ok, string detail = "");

    public static void Run(Action<string, bool, string> check, Action<string, bool> report)
    {
        _ = report;
        CheckFn C = (name, ok, detail) => check(name, ok, detail);
        CheckConfig(C);
        CheckThinking(C);
        CheckProvider(C);
        CheckRuntime(C);
        CheckKeyProtector(C);
        CheckWebSearch(C);
    }

    private static void CheckConfig(CheckFn C)
    {
        var config = new AiConfig();
        C("AI 配置默认值：默认关闭 / DeepSeek 地址 / deepseek-flash / 400 token / 关闭思考",
            !config.Enabled && config.BaseUrl == "https://api.deepseek.com" && config.Model == "deepseek-flash"
            && config.MaxTokens == 400 && config.Thinking == AiThinkingLevel.Off && config.WebSearchEnabled,
            $"{config.Enabled} / {config.BaseUrl} / {config.Model} / {config.MaxTokens} / {config.Thinking}");
        C("AI 配置默认值：temperature 0.7 / 超时 60 秒", Math.Abs(config.Temperature - 0.7) < 0.001 && config.TimeoutSeconds == 60);
        C("AI 工具开关：没登记过默认启用", config.IsToolEnabled("new-tool"));
        config.SetToolEnabled("new-tool", false);
        C("AI 工具开关：登记 false 后关闭", !config.IsToolEnabled("new-tool"));
        config.SetToolEnabled("new-tool", true);
        C("AI 工具开关：重新打开恢复", config.IsToolEnabled("new-tool"));

        var fakeAiTool = new FakeAiTool();
        var discovered = AiToolRegistry.Discover(new ITool[] { fakeAiTool, new FakePlainTool() });
        C("AI 工具注册：只收集实现 IAiTool 的工具，并带上功能名 / 说明",
            discovered.Count == 1 && discovered[0].ToolId == "fake-ai" && discovered[0].FeatureName == "AI 测试"
            && discovered[0].FeatureDescription.Contains("测试说明"),
            string.Join(" / ", discovered.Select(item => item.ToolId)));

        var json = JsonSerializer.Serialize(config, YuLiangToolkit.Core.Storage.JsonFileStore.Options);
        var restored = JsonSerializer.Deserialize<AiConfig>(json, YuLiangToolkit.Core.Storage.JsonFileStore.Options);
        C("AI 配置 JSON 往返：Key / 模型 / 开关都保留",
            restored is not null && restored.Model == config.Model && restored.IsToolEnabled("new-tool"));
    }

    private static void CheckThinking(CheckFn C)
    {
        C("思考强度：关闭 / 低 / 中 / 高 的配置字符串往返",
            AiThinkingLevels.FromConfig(AiThinkingLevels.ToConfig(AiThinkingLevel.High)) == AiThinkingLevel.High
            && AiThinkingLevels.FromConfig("max") == AiThinkingLevel.High
            && AiThinkingLevels.FromConfig("乱写") == AiThinkingLevel.Off);
        C("思考强度：low / high / max 映射",
            AiThinkingLevels.ToReasoningEffort(AiThinkingLevel.Low) == "low"
            && AiThinkingLevels.ToReasoningEffort(AiThinkingLevel.Medium) == "high"
            && AiThinkingLevels.ToReasoningEffort(AiThinkingLevel.High) == "max"
            && AiThinkingLevels.ToReasoningEffort(AiThinkingLevel.Off) == "");
    }

    private static void CheckProvider(CheckFn C)
    {
        C("接口地址归一化：空 / 末尾斜杠 / 没写协议",
            OpenAiCompatibleProvider.NormalizeBaseUrl("") == "https://api.deepseek.com"
            && OpenAiCompatibleProvider.NormalizeBaseUrl("api.deepseek.com/") == "https://api.deepseek.com"
            && OpenAiCompatibleProvider.NormalizeBaseUrl("http://127.0.0.1:8080/") == "http://127.0.0.1:8080");

        using var provider = new OpenAiCompatibleProvider();
        var options = new AiProviderOptions
        {
            ApiKey = "sk-test",
            Model = "deepseek-flash",
            MaxTokens = 400,
            Temperature = 0.7,
            Thinking = AiThinkingLevel.Off,
            JsonOutput = true,
        };
        var body = provider.BuildRequestBody(options, new[]
        {
            AiChatTurn.System("你是测试"),
            AiChatTurn.User("你好"),
        });
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var messages = root.GetProperty("messages");
        C("请求体：model / 两条 messages / max_tokens 400 / stream=false",
            root.GetProperty("model").GetString() == "deepseek-flash"
            && messages.GetArrayLength() == 2
            && root.GetProperty("max_tokens").GetInt32() == 400
            && root.GetProperty("stream").GetBoolean() == false);
        C("请求体：默认关闭思考带 thinking=disabled 与 temperature",
            root.GetProperty("thinking").GetProperty("type").GetString() == "disabled"
            && root.TryGetProperty("temperature", out var temperature) && Math.Abs(temperature.GetDouble() - 0.7) < 0.001
            && !root.TryGetProperty("reasoning_effort", out _));
        C("请求体：JSON 输出带 response_format=json_object",
            root.GetProperty("response_format").GetProperty("type").GetString() == "json_object");

        var thinkingBody = provider.BuildRequestBody(new AiProviderOptions
        {
            ApiKey = "sk-test", Model = "deepseek-flash", Thinking = AiThinkingLevel.High, MaxTokens = 100,
        }, new[] { AiChatTurn.User("hi") });
        using var thinkingDocument = JsonDocument.Parse(thinkingBody);
        var thinkingRoot = thinkingDocument.RootElement;
        C("请求体：打开思考带 thinking=enabled + reasoning_effort=max 且不发 temperature",
            thinkingRoot.GetProperty("thinking").GetProperty("type").GetString() == "enabled"
            && thinkingRoot.GetProperty("reasoning_effort").GetString() == "max"
            && !thinkingRoot.TryGetProperty("temperature", out _));

        var responseJson = "{\"id\":\"x\",\"model\":\"deepseek-flash\",\"choices\":[{\"message\":{\"content\":\"正常\"}}],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":3}}";
        var parsed = provider.ParseResponse(responseJson);
        C("响应解析：正文 / prompt token / completion token / 模型",
            parsed.Ok && parsed.Text == "正常" && parsed.PromptTokens == 12 && parsed.CompletionTokens == 3
            && parsed.Model == "deepseek-flash");
        C("响应解析：401 提示包含 API Key", OpenAiCompatibleProvider.MapHttpError(HttpStatusCode.Unauthorized).Contains("API Key"));
        C("响应解析：429 提示包含频繁 / 稍等",
            OpenAiCompatibleProvider.MapHttpError(HttpStatusCode.TooManyRequests).Contains("频繁")
            || OpenAiCompatibleProvider.MapHttpError(HttpStatusCode.TooManyRequests).Contains("稍等"));
    }

    private static void CheckRuntime(CheckFn C)
    {
        AiRuntime.Initialize();
        var config = AiRuntime.Config;
        var oldEnabled = config.Enabled;
        var oldKey = config.ApiKeyProtected;
        var oldProvider = config.ProviderId;
        var toolId = "ai-core-check-" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            config.Enabled = true;
            config.ApiKeyProtected = AiKeyProtector.Protect("sk-core-check");
            config.SetToolEnabled(toolId, true);
            var options = AiRuntime.CreateOptions(toolId);
            C("AiRuntime：总开关 + 工具开关 + Key 都满足时创建可用参数",
                options.IsUsable && options.ApiKey == "sk-core-check" && options.Model == config.Model);

            config.SetToolEnabled(toolId, false);
            var disabled = AiRuntime.CreateOptions(toolId);
            C("AiRuntime：单个工具关掉后 Key 为空（不会给工具偷偷调用）", !disabled.IsUsable);
            config.SetToolEnabled(toolId, true);

            AiRuntime.RegisterProvider("ai-core-fake", _ => new FakeAiProvider());
            config.ProviderId = "ai-core-fake";
            var reply = AiRuntime.ChatAsync(toolId, new AiChatRequest
            {
                Messages = new[] { AiChatTurn.User("ping") },
            }).GetAwaiter().GetResult();
            C("AiRuntime：注册自定义 Provider 后可以走完 ChatAsync 扩展链路",
                reply.Ok && reply.Text == "fake-ok", reply.Error ?? "");
        }
        finally
        {
            config.Enabled = oldEnabled;
            config.ApiKeyProtected = oldKey;
            config.ProviderId = oldProvider;
            config.SetToolEnabled(toolId, true);
        }
    }

    private static void CheckKeyProtector(CheckFn C)
    {
        var protectedValue = AiKeyProtector.Protect("sk-dpapi-check");
        C("AI Key：DPAPI 落盘是 dpapi: 前缀、不含明文",
            protectedValue.StartsWith(AiKeyProtector.Prefix, StringComparison.Ordinal)
            && !protectedValue.Contains("sk-dpapi-check", StringComparison.Ordinal));
        C("AI Key：同一 Windows 用户能解回原文", AiKeyProtector.Unprotect(protectedValue) == "sk-dpapi-check");
        C("AI Key：空值 / 历史明文兼容", AiKeyProtector.Unprotect("") == "" && AiKeyProtector.Unprotect("plain-key") == "plain-key");
        C("AI Key：打码文案不泄露完整明文", !AiKeyProtector.Describe(protectedValue).Contains("sk-dpapi-check", StringComparison.Ordinal));
    }

    private static void CheckWebSearch(CheckFn C)
    {
        const string html = """
            <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2Fapp">Example App</a>
            <div class="result__snippet">This is an app cache folder.</div>
            <a rel="nofollow" class="result__a" href="https://example.org/two">Second Result</a>
            <div class="result__snippet">Second snippet.</div>
            """;
        var results = DuckDuckGoWebSearchProvider.ParseHtml(html, 2);
        C("联网搜索：解析 DuckDuckGo HTML 的标题 / 链接 / 摘要",
            results.Count == 2 && results[0].Title == "Example App" && results[0].Url == "https://example.com/app"
            && results[0].Snippet.Contains("cache") && results[1].Title == "Second Result");
        C("联网搜索：空 HTML / 0 条结果安全返回", DuckDuckGoWebSearchProvider.ParseHtml("", 3).Count == 0);

        const string bingHtml = """
            <li class="b_algo"><h2><a href="https://example.com/bing">Bing Example</a></h2><p>Bing snippet here.</p></li>
            """;
        var bingResults = BingWebSearchProvider.ParseHtml(bingHtml, 2);
        C("联网搜索：解析 Bing HTML 的标题 / 链接 / 摘要",
            bingResults.Count == 1 && bingResults[0].Title == "Bing Example"
            && bingResults[0].Url == "https://example.com/bing" && bingResults[0].Snippet.Contains("Bing snippet"));
    }

    private sealed class FakeAiTool : ITool, IAiTool
    {
        public string Id => "fake-ai";
        public string Name => "假 AI 工具";
        public string Description => "测试";
        public string EmojiIcon => "🧪";
        public string Category => "开发";
        public int Order => 999;
        public System.Windows.FrameworkElement CreateView() => new System.Windows.Controls.TextBlock();
        public string AiFeatureName => "AI 测试";
        public string AiFeatureDescription => "测试说明";
    }

    private sealed class FakePlainTool : ITool
    {
        public string Id => "fake-plain";
        public string Name => "假普通工具";
        public string Description => "测试";
        public string EmojiIcon => "🧪";
        public string Category => "开发";
        public int Order => 999;
        public System.Windows.FrameworkElement CreateView() => new System.Windows.Controls.TextBlock();
    }

    private sealed class FakeAiProvider : IAiProvider
    {
        public string Id => "ai-core-fake";
        public Task<AiChatResult> ChatAsync(AiProviderOptions options, IReadOnlyList<AiChatTurn> messages,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new AiChatResult { Ok = true, Text = "fake-ok", Model = options.Model });
        public void Dispose() { }
    }
}
