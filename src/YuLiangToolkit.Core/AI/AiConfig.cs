using System.Text.Json.Serialization;
using YuLiangToolkit.Core.Configuration;

namespace YuLiangToolkit.Core.AI;

/// <summary>
/// 全程序共用的 AI 配置 → <c>Config\ai\config.json</c>（主页设置 → AI 设置）。
///
/// <para><b>为什么单独一份配置</b>：AI 是跨工具能力，不应该塞进某一个工具（例如 Live2D）的配置里。
/// 统一放在这里之后，任何工具只要调用 <see cref="AiRuntime"/> 就自动共享同一套 Key / 地址 / 模型；
/// 以后新增 AI 工具也不用重复填 Key。</para>
///
/// <para><b>Key 的保护</b>：持久化的是 <see cref="ApiKeyProtected"/>（DPAPI 密文），
/// 明文只在内存里通过 <see cref="AiRuntime.GetApiKey"/> 临时解密。</para>
/// </summary>
public sealed class AiConfig : ToolConfig
{
    private bool _enabled;
    private string _providerId = AiProviderIds.OpenAiCompatible;
    private string _apiKeyProtected = "";
    private string _baseUrl = AiDefaults.DefaultBaseUrl;
    private string _model = AiDefaults.DefaultModel;
    private string _thinkingLevel = AiThinkingLevels.ToConfig(AiThinkingLevel.Off);
    private int _maxTokens = AiDefaults.DefaultMaxTokens;
    private double _temperature = AiDefaults.DefaultTemperature;
    private int _timeoutSeconds = AiDefaults.DefaultTimeoutSeconds;
    private bool _webSearchEnabled = true;

    /// <summary>AI 功能总开关（默认关）。关掉后所有工具的 AI 功能都不工作。</summary>
    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }

    /// <summary>使用的 Provider Id（默认 OpenAI 兼容协议）。</summary>
    public string ProviderId
    {
        get => _providerId;
        set => Set(ref _providerId, value ?? "");
    }

    /// <summary>API Key 的 DPAPI 密文（<c>dpapi:...</c>；空 = 未填写）。</summary>
    public string ApiKeyProtected
    {
        get => _apiKeyProtected;
        set => Set(ref _apiKeyProtected, value ?? "");
    }

    /// <summary>接口根地址（默认 DeepSeek 官方；兼容任何 OpenAI 协议中转 / 本地服务）。</summary>
    public string BaseUrl
    {
        get => _baseUrl;
        set => Set(ref _baseUrl, value ?? "");
    }

    /// <summary>模型名（默认 <c>deepseek-flash</c>）。</summary>
    public string Model
    {
        get => _model;
        set => Set(ref _model, value ?? "");
    }

    /// <summary>默认思考强度（配置里存中文值：关闭 / 低 / 中 / 高）。</summary>
    public string ThinkingLevel
    {
        get => _thinkingLevel;
        set => Set(ref _thinkingLevel, value ?? AiThinkingLevels.ToConfig(AiThinkingLevel.Off));
    }

    /// <summary>默认单次最大 token（1 ~ 32768；默认 400）。</summary>
    public int MaxTokens
    {
        get => _maxTokens;
        set => Set(ref _maxTokens, Math.Clamp(value, 1, 32768));
    }

    /// <summary>默认 temperature（0 ~ 2，默认 0.7）。</summary>
    public double Temperature
    {
        get => _temperature;
        set => Set(ref _temperature, Math.Clamp(value, 0, 2));
    }

    /// <summary>默认请求超时（秒，5 ~ 300，默认 60）。</summary>
    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => Set(ref _timeoutSeconds, Math.Clamp(value, 5, 300));
    }

    /// <summary>AI 分析类功能是否默认允许联网搜索补充资料（单个功能仍可在调用时关闭）。</summary>
    public bool WebSearchEnabled
    {
        get => _webSearchEnabled;
        set => Set(ref _webSearchEnabled, value);
    }

    /// <summary>
    /// 按工具的启用开关（工具 Id → 是否启用）。<b>缺省 = 启用</b>：
    /// 新加 AI 工具默认就能用，用户想关再关；这样不会因为忘记登记而让新功能的开关永远打不开。
    /// </summary>
    public Dictionary<string, bool> ToolEnabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>是否填了可用 Key（不暴露明文）。</summary>
    [JsonIgnore]
    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKeyProtected);

    /// <summary>取某个工具的 AI 开关（没有登记过 = 默认启用）。</summary>
    public bool IsToolEnabled(string toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return true;
        return !ToolEnabled.TryGetValue(toolId, out var enabled) || enabled;
    }

    /// <summary>设置某个工具的 AI 开关（会触发自动落盘）。</summary>
    public void SetToolEnabled(string toolId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return;
        ToolEnabled[toolId] = enabled;
        OnPropertyChanged(nameof(ToolEnabled));
    }

    /// <summary>当前思考强度枚举（配置值认不出时按关闭）。</summary>
    [JsonIgnore]
    public AiThinkingLevel Thinking => AiThinkingLevels.FromConfig(ThinkingLevel);
}
