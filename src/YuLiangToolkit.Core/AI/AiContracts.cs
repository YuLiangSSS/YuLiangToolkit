using YuLiangToolkit.Core.Tools;

namespace YuLiangToolkit.Core.AI;

/// <summary>
/// 全程序统一的 AI 思考强度：<see cref="Off"/> = 关闭思考（最省 token，默认），
/// <see cref="Low"/> / <see cref="Medium"/> / <see cref="High"/> = 打开思考并分别映射到
/// <c>reasoning_effort</c> 的 <c>low</c> / <c>high</c> / <c>max</c>。
///
/// <para>与 Live2D 中的同名枚举保持同样的取值，方便把旧配置迁过来；新功能统一用本命名空间里的这一套。</para>
/// </summary>
public enum AiThinkingLevel
{
    /// <summary>关闭思考：最快、最省 token。</summary>
    Off = 0,

    /// <summary>低强度思考。</summary>
    Low = 1,

    /// <summary>中强度思考。</summary>
    Medium = 2,

    /// <summary>高强度思考（最费 token）。</summary>
    High = 3,
}

/// <summary>思考强度的配置字符串 / 界面文案 / 请求参数映射（纯静态，自检可测）。</summary>
public static class AiThinkingLevels
{
    /// <summary>界面下拉里的显示文案（顺序与 <see cref="AiThinkingLevel"/> 一致）。</summary>
    public static IReadOnlyList<string> DisplayNames { get; } = new[]
    {
        "关闭（最省 token）", "低", "中", "高",
    };

    /// <summary>配置里存的中文值（<see cref="AiThinkingLevel"/>）。</summary>
    public static string ToConfig(AiThinkingLevel level) => level switch
    {
        AiThinkingLevel.Low => "低",
        AiThinkingLevel.Medium => "中",
        AiThinkingLevel.High => "高",
        _ => "关闭",
    };

    /// <summary>从配置字符串解析（无法识别 = 关闭）。</summary>
    public static AiThinkingLevel FromConfig(string? text) => (text ?? "").Trim() switch
    {
        "低" or "low" or "Low" => AiThinkingLevel.Low,
        "中" or "medium" or "Medium" => AiThinkingLevel.Medium,
        "高" or "high" or "High" or "max" => AiThinkingLevel.High,
        _ => AiThinkingLevel.Off,
    };

    /// <summary>是否打开思考模式。</summary>
    public static bool IsThinkingEnabled(AiThinkingLevel level) => level != AiThinkingLevel.Off;

    /// <summary>请求体里的 <c>reasoning_effort</c>（关闭思考时返回空串 = 不发这个字段）。</summary>
    public static string ToReasoningEffort(AiThinkingLevel level) => level switch
    {
        AiThinkingLevel.Low => "low",
        AiThinkingLevel.Medium => "high",
        AiThinkingLevel.High => "max",
        _ => "",
    };

    /// <summary>把 <see cref="DisplayNames"/> 的下标转成枚举（越界 = 关闭）。</summary>
    public static AiThinkingLevel FromDisplayIndex(int index) => index switch
    {
        1 => AiThinkingLevel.Low,
        2 => AiThinkingLevel.Medium,
        3 => AiThinkingLevel.High,
        _ => AiThinkingLevel.Off,
    };

    /// <summary>枚举 → <see cref="DisplayNames"/> 下标。</summary>
    public static int ToDisplayIndex(AiThinkingLevel level) => (int)level;
}

/// <summary>一轮对话（发给 API 的 role / content；role 只有 user / assistant / system）。</summary>
public sealed class AiChatTurn
{
    /// <summary>角色：<c>system</c> / <c>user</c> / <c>assistant</c>。</summary>
    public string Role { get; init; } = "user";

    /// <summary>内容（纯文本）。</summary>
    public string Text { get; init; } = "";

    /// <summary>快捷构造用户消息。</summary>
    public static AiChatTurn User(string text) => new() { Role = "user", Text = text };

    /// <summary>快捷构造系统消息。</summary>
    public static AiChatTurn System(string text) => new() { Role = "system", Text = text };

    /// <summary>快捷构造助手消息。</summary>
    public static AiChatTurn Assistant(string text) => new() { Role = "assistant", Text = text };
}

/// <summary>
/// 一次 AI 请求的通用参数。各功能只描述「要问什么」，Key / 地址 / 模型等全局配置由
/// <see cref="AiRuntime"/> 统一补齐，未来接入新模型 / 新 Provider 时工具代码不用改。
/// </summary>
public sealed class AiChatRequest
{
    /// <summary>消息列表（按对话顺序）。</summary>
    public IReadOnlyList<AiChatTurn> Messages { get; init; } = Array.Empty<AiChatTurn>();

    /// <summary>可选的系统提示词（会插到消息列表最前面）。</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>单次请求的 max_tokens 覆盖值（null = 用全局设置）。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>temperature 覆盖值（null = 用全局设置）。</summary>
    public double? Temperature { get; init; }

    /// <summary>是否要求模型输出 JSON（默认 false）。</summary>
    public bool JsonOutput { get; init; }

    /// <summary>思考强度覆盖值（null = 用全局设置）。</summary>
    public AiThinkingLevel? Thinking { get; init; }

    /// <summary>是否允许本次请求使用联网搜索补充资料（默认 false）。</summary>
    public bool AllowWebSearch { get; init; }

    /// <summary>联网搜索关键词（<see cref="AllowWebSearch"/> = true 时使用；空 = 不搜索）。</summary>
    public string? SearchQuery { get; init; }
}

/// <summary>一次 AI 调用的结果（成功 / 失败都通过它返回，不向调用方抛网络异常）。</summary>
public sealed class AiChatResult
{
    /// <summary>是否成功。</summary>
    public bool Ok { get; init; }

    /// <summary>模型回复正文（失败时为空）。</summary>
    public string Text { get; init; } = "";

    /// <summary>prompt token 数（未知 = 0）。</summary>
    public int PromptTokens { get; init; }

    /// <summary>completion token 数（未知 = 0）。</summary>
    public int CompletionTokens { get; init; }

    /// <summary>失败原因（成功为空）。</summary>
    public string? Error { get; init; }

    /// <summary>原始返回内容（排错用，可能很长）。</summary>
    public string? RawContent { get; init; }

    /// <summary>实际使用的模型名。</summary>
    public string Model { get; init; } = "";

    /// <summary>构造失败结果。</summary>
    public static AiChatResult Fail(string error, string? raw = null) => new()
    {
        Ok = false,
        Error = error,
        RawContent = raw,
    };
}

/// <summary>Provider 层需要的参数快照（由 <see cref="AiRuntime"/> 从全局配置现读）。</summary>
public sealed class AiProviderOptions
{
    /// <summary>API Key（明文，只在内存中；落盘由 <see cref="AiKeyProtector"/> 加密）。</summary>
    public string ApiKey { get; init; } = "";

    /// <summary>接口根地址（默认 <c>https://api.deepseek.com</c>）。</summary>
    public string BaseUrl { get; init; } = AiDefaults.DefaultBaseUrl;

    /// <summary>模型名（默认 <c>deepseek-flash</c>）。</summary>
    public string Model { get; init; } = AiDefaults.DefaultModel;

    /// <summary>思考强度。</summary>
    public AiThinkingLevel Thinking { get; init; } = AiThinkingLevel.Off;

    /// <summary>单次请求最大 token（1 ~ 32768，默认 400）。</summary>
    public int MaxTokens { get; init; } = AiDefaults.DefaultMaxTokens;

    /// <summary>temperature（0 ~ 2，默认 0.7）。</summary>
    public double Temperature { get; init; } = AiDefaults.DefaultTemperature;

    /// <summary>请求超时（秒，5 ~ 300，默认 60）。</summary>
    public int TimeoutSeconds { get; init; } = AiDefaults.DefaultTimeoutSeconds;

    /// <summary>是否要求 JSON 输出。</summary>
    public bool JsonOutput { get; init; }

    /// <summary>是否可用（有 Key）。</summary>
    public bool IsUsable => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>全局 AI 默认值（唯一来源，工具 / 设置页 / 自检都引用这里）。</summary>
public static class AiDefaults
{
    /// <summary>默认接口根地址。</summary>
    public const string DefaultBaseUrl = "https://api.deepseek.com";

    /// <summary>默认模型。</summary>
    public const string DefaultModel = "deepseek-flash";

    /// <summary>默认单次最大 token（通用功能比桌宠聊天需要多一点）。</summary>
    public const int DefaultMaxTokens = 400;

    /// <summary>默认 temperature。</summary>
    public const double DefaultTemperature = 0.7;

    /// <summary>默认超时（秒）。</summary>
    public const int DefaultTimeoutSeconds = 60;
}

/// <summary>测试连接结果。</summary>
public sealed class AiTestResult
{
    /// <summary>是否成功。</summary>
    public bool Ok { get; init; }

    /// <summary>界面文案（成功：模型 / 往返耗时；失败：中文原因）。</summary>
    public string Message { get; init; } = "";

    /// <summary>往返耗时（毫秒）。</summary>
    public int LatencyMs { get; init; }
}

/// <summary>
/// AI Provider 抽象：任何兼容 Chat Completions 的服务（DeepSeek / OpenAI / 中转站 / 本地模型）
/// 都可以实现它并注册到 <see cref="AiRuntime.RegisterProvider"/>。以后换服务只改配置里的 ProviderId。
/// </summary>
public interface IAiProvider : IDisposable
{
    /// <summary>Provider 唯一 Id（配置里保存这个值）。</summary>
    string Id { get; }

    /// <summary>发一次对话请求（失败返回 <see cref="AiChatResult.Ok"/> = false，不抛网络异常）。</summary>
    Task<AiChatResult> ChatAsync(AiProviderOptions options, IReadOnlyList<AiChatTurn> messages, CancellationToken cancellationToken = default);
}

/// <summary>内置 Provider Id 常量。</summary>
public static class AiProviderIds
{
    /// <summary>OpenAI Chat Completions 兼容协议（DeepSeek 官方也用它）。</summary>
    public const string OpenAiCompatible = "openai-compatible";
}

/// <summary>
/// 有 AI 功能的工具实现的接口：主页设置会<b>自动</b>把实现它的工具列进「按工具启用」列表，
/// 以后新增 AI 工具只要实现这个接口，不用改设置页。
/// </summary>
public interface IAiTool
{
    /// <summary>AI 功能名称（例如「AI 聊天 · 好感度」）。</summary>
    string AiFeatureName { get; }

    /// <summary>一句说明（设置页里显示在这个工具名下面）。</summary>
    string AiFeatureDescription { get; }
}

/// <summary>设置页「按工具启用」列表里的一项（由 <see cref="AiToolRegistry"/> 从工具实例生成）。</summary>
public sealed record AiToolDescriptor(string ToolId, string ToolName, string FeatureName, string FeatureDescription);

/// <summary>从已发现工具里收集 AI 能力的注册表。</summary>
public static class AiToolRegistry
{
    /// <summary>按工具目录顺序收集所有实现 <see cref="IAiTool"/> 的工具。</summary>
    public static IReadOnlyList<AiToolDescriptor> Discover(IEnumerable<ITool>? tools)
    {
        if (tools is null) return Array.Empty<AiToolDescriptor>();
        return tools
            .Where(tool => tool is not null and IAiTool)
            .Select(tool =>
            {
                var ai = (IAiTool)tool;
                return new AiToolDescriptor(tool.Id, tool.Name, ai.AiFeatureName, ai.AiFeatureDescription);
            })
            .ToList();
    }
}
