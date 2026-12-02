using System.IO;
using System.Text.Json;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Storage;

namespace YuLiangToolkit.Core.AI;

/// <summary>
/// 全程序 AI 能力的统一入口（静态门面）。工具不直接碰配置 / HttpClient，只调用这里：
/// <code>
/// var result = await AiRuntime.ChatAsync("my-tool", new AiChatRequest
/// {
///     SystemPrompt = "你是……",
///     Messages = new[] { AiChatTurn.User("……") },
///     JsonOutput = true,
/// });
/// </code>
///
/// <para><b>扩展方式</b>：</para>
/// <list type="bullet">
///   <item>新增 AI 工具：实现 <see cref="IAiTool"/>（设置页自动出现开关）+ 调用 <see cref="ChatAsync"/>；</item>
///   <item>换模型服务：实现 <see cref="IAiProvider"/> 并 <see cref="RegisterProvider"/>，配置里改 ProviderId；</item>
///   <item>换联网搜索：实现 <see cref="IAiWebSearchProvider"/> 并赋给 <see cref="AiWebSearch.Provider"/>；</item>
///   <item>新增分析 / 写作 / 对话等场景：构造不同的 <see cref="AiChatRequest"/> 即可，不需要改 Core。</item>
/// </list>
/// </summary>
public static class AiRuntime
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Func<AiProviderOptions, IAiProvider>> ProviderFactories =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, IAiProvider> ProviderCache = new(StringComparer.OrdinalIgnoreCase);

    private static AiConfig? _config;
    private static ToolConfigStore? _store;
    private static bool _initializing;

    /// <summary>
    /// 配置属性变化的静态转发器。必须是静态字段而不是匿名 lambda：
    /// <see cref="Reload"/> 会反复初始化，匿名 lambda 每次都会多挂一份订阅，
    /// <see cref="ConfigChanged"/> 就会被触发多次。
    /// </summary>
    private static readonly System.ComponentModel.PropertyChangedEventHandler OnConfigPropertyChanged =
        (_, _) =>
        {
            try { ConfigChanged?.Invoke(null, EventArgs.Empty); } catch { /* 订阅方异常不影响保存 */ }
        };

    static AiRuntime()
    {
        RegisterProvider(AiProviderIds.OpenAiCompatible, _ => new OpenAiCompatibleProvider());
    }

    /// <summary>配置变化（改 Key / 模型 / 工具开关等）时触发；订阅方自行切 UI 线程。</summary>
    public static event EventHandler? ConfigChanged;

    /// <summary>全局 AI 配置（第一次访问时自动加载 <c>Config\ai\config.json</c>）。</summary>
    public static AiConfig Config
    {
        get
        {
            EnsureInitialized();
            return _config!;
        }
    }

    /// <summary>是否已经初始化（判断用，不会触发加载）。</summary>
    public static bool IsInitialized
    {
        get { lock (Gate) return _config is not null; }
    }

    /// <summary>
    /// 初始化（幂等）：加载全局配置；首次升级时把 Live2D 旧版配置里的 Key / 地址 / 模型迁移过来，
    /// 避免老用户升级后还要重填一次。App 启动时调用；任何工具第一次访问 <see cref="Config"/> 也会自动调用。
    /// </summary>
    public static void Initialize()
    {
        EnsureInitialized();
    }

    /// <summary>取当前明文 API Key（解不开 / 没填返回空串；不抛异常）。</summary>
    public static string GetApiKey()
    {
        try { return AiKeyProtector.Unprotect(Config.ApiKeyProtected); }
        catch { return ""; }
    }

    /// <summary>全局总开关 + 单个工具开关是否都允许该工具使用 AI（不检查 Key）。</summary>
    public static bool IsToolEnabled(string toolId)
    {
        var config = Config;
        return config.Enabled && config.IsToolEnabled(toolId);
    }

    /// <summary>该工具此刻能否真正调用 AI（总开关 / 工具开关 / Key 都满足）。</summary>
    public static bool IsToolReady(string toolId) => IsToolEnabled(toolId) && !string.IsNullOrWhiteSpace(GetApiKey());

    /// <summary>
    /// 为某个工具创建请求参数（工具开关关着 / 总开关关着时也返回参数，只是 Key 为空；
    /// 这样调用方可以用统一逻辑判断「离线」而不是分支处理）。
    /// </summary>
    public static AiProviderOptions CreateOptions(string toolId, AiChatRequest? request = null)
    {
        var config = Config;
        var enabled = config.Enabled && config.IsToolEnabled(toolId);
        return new AiProviderOptions
        {
            ApiKey = enabled ? GetApiKey() : "",
            BaseUrl = OpenAiCompatibleProvider.NormalizeBaseUrl(config.BaseUrl),
            Model = string.IsNullOrWhiteSpace(config.Model) ? AiDefaults.DefaultModel : config.Model.Trim(),
            Thinking = request?.Thinking ?? config.Thinking,
            MaxTokens = Math.Clamp(request?.MaxTokens ?? config.MaxTokens, 1, 32768),
            Temperature = Math.Clamp(request?.Temperature ?? config.Temperature, 0, 2),
            TimeoutSeconds = Math.Clamp(config.TimeoutSeconds, 5, 300),
            JsonOutput = request?.JsonOutput ?? false,
        };
    }

    /// <summary>
    /// 发一次 AI 请求（带工具级开关 / Key 检查 / 可选联网搜索补充）。失败统一返回
    /// <see cref="AiChatResult.Ok"/> = false 的中文结果，不向调用方抛异常。
    /// </summary>
    public static async Task<AiChatResult> ChatAsync(string toolId, AiChatRequest request,
        CancellationToken cancellationToken = default)
    {
        request ??= new AiChatRequest();
        var config = Config;

        if (!config.Enabled)
            return AiChatResult.Fail("AI 功能总开关还没打开：请到主页设置 → AI 设置里启用");
        if (!config.IsToolEnabled(toolId))
            return AiChatResult.Fail("这个工具的 AI 功能已在主页设置 → AI 设置里关闭");

        var apiKey = GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            return AiChatResult.Fail("还没填写 API Key：请到主页设置 → AI 设置里填写");

        var messages = new List<AiChatTurn>();
        var systemPrompt = request.SystemPrompt ?? "";

        if (request.AllowWebSearch && config.WebSearchEnabled && !string.IsNullOrWhiteSpace(request.SearchQuery))
        {
            var context = await AiWebSearch.BuildContextAsync(request.SearchQuery, 4, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(context))
            {
                systemPrompt += (systemPrompt.Length > 0 ? "\n\n" : "") +
                                "下面是联网搜索到的公开资料，仅供判断参考；如果与常识冲突，以资料为准并说明不确定的地方：\n" + context;
            }
        }

        if (!string.IsNullOrWhiteSpace(systemPrompt)) messages.Add(AiChatTurn.System(systemPrompt));
        if (request.Messages is { Count: > 0 }) messages.AddRange(request.Messages);

        var options = CreateOptions(toolId, request);
        options = new AiProviderOptions
        {
            ApiKey = apiKey,
            BaseUrl = options.BaseUrl,
            Model = options.Model,
            Thinking = options.Thinking,
            MaxTokens = options.MaxTokens,
            Temperature = options.Temperature,
            TimeoutSeconds = options.TimeoutSeconds,
            JsonOutput = options.JsonOutput,
        };

        try
        {
            var provider = ResolveProvider(config.ProviderId);
            return await provider.ChatAsync(options, messages, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return AiChatResult.Fail("请求已取消");
        }
        catch (Exception ex)
        {
            return AiChatResult.Fail("AI 请求失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 测试连接（设置页按钮 / 自检）：不要求总开关已打开，只看当前填的 Key / 地址 / 模型是否可用。
    /// </summary>
    public static async Task<AiTestResult> TestConnectionAsync(AiProviderOptions? optionsOverride = null,
        CancellationToken cancellationToken = default)
    {
        var config = Config;
        var options = optionsOverride ?? new AiProviderOptions
        {
            ApiKey = GetApiKey(),
            BaseUrl = OpenAiCompatibleProvider.NormalizeBaseUrl(config.BaseUrl),
            Model = string.IsNullOrWhiteSpace(config.Model) ? AiDefaults.DefaultModel : config.Model.Trim(),
            Thinking = AiThinkingLevel.Off,
            MaxTokens = 16,
            Temperature = config.Temperature,
            TimeoutSeconds = config.TimeoutSeconds,
        };

        if (string.IsNullOrWhiteSpace(options.ApiKey))
            return new AiTestResult { Ok = false, Message = "还没填写 API Key" };

        try
        {
            var provider = ResolveProvider(config.ProviderId);
            if (provider is OpenAiCompatibleProvider compatible)
                return await compatible.TestAsync(options, cancellationToken).ConfigureAwait(false);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var reply = await provider.ChatAsync(options, new[]
            {
                AiChatTurn.System("你是连通性测试助手，只回复两个字：正常"),
                AiChatTurn.User("只回复两个字：正常"),
            }, cancellationToken).ConfigureAwait(false);
            watch.Stop();
            return new AiTestResult
            {
                Ok = reply.Ok,
                Message = reply.Ok ? $"连接成功：往返 {watch.ElapsedMilliseconds} 毫秒" : "连接失败：" + reply.Error,
                LatencyMs = (int)watch.ElapsedMilliseconds,
            };
        }
        catch (Exception ex)
        {
            return new AiTestResult { Ok = false, Message = "连接失败：" + ex.Message };
        }
    }

    /// <summary>
    /// 注册 / 替换一个 Provider 工厂（扩展点）。重复注册同一个 Id 会覆盖旧的。
    /// </summary>
    public static void RegisterProvider(string id, Func<AiProviderOptions, IAiProvider> factory)
    {
        if (string.IsNullOrWhiteSpace(id) || factory is null) return;
        lock (Gate)
        {
            ProviderFactories[id] = factory;
            if (ProviderCache.Remove(id, out var old))
            {
                try { old.Dispose(); } catch { /* 忽略 */ }
            }
        }
    }

    /// <summary>立刻把 AI 配置写盘（设置页 / 迁移用；平时自动保存即可）。</summary>
    public static void Save() => _store?.SaveNow();

    /// <summary>重新从磁盘读配置（配置导入 / 重建后可用）；已加载对象会被原地刷新。</summary>
    public static void Reload()
    {
        lock (Gate)
        {
            _config = null;
            _store = null;
        }
        EnsureInitialized();
    }

    private static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (_config is not null || _initializing) return;
            _initializing = true;
            try
            {
                var store = ToolConfigStore.For("ai");
                var wasMissing = !store.Exists;
                var config = store.Load<AiConfig>();
                _store = store;

                if (wasMissing) TryMigrateLegacyLive2D(config, store);

                _config = config;
                // 先摘再挂：同一个配置实例反复初始化（Reload / 导入配置）时订阅不重复
                config.PropertyChanged -= OnConfigPropertyChanged;
                config.PropertyChanged += OnConfigPropertyChanged;
            }
            finally
            {
                _initializing = false;
            }
        }
    }

    private static IAiProvider ResolveProvider(string? providerId)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? AiProviderIds.OpenAiCompatible : providerId.Trim();
        lock (Gate)
        {
            if (ProviderCache.TryGetValue(id, out var existing)) return existing;
            if (!ProviderFactories.TryGetValue(id, out var factory))
                throw new InvalidOperationException($"没有注册 AI Provider：{id}");
            var provider = factory(new AiProviderOptions());
            ProviderCache[id] = provider;
            return provider;
        }
    }

    /// <summary>
    /// 首次升级迁移：全局 AI 配置第一次创建时，从旧版 Live2D 配置里复制 API Key / 地址 / 模型 /
    /// 思考强度 / token 上限，并把总开关打开（用户以前在 Live2D 里填过 Key，说明本来就在用 AI）。
    /// 只读旧 JSON，不修改 Live2D 配置文件。
    /// </summary>
    private static void TryMigrateLegacyLive2D(AiConfig config, ToolConfigStore store)
    {
        try
        {
            var legacyPath = Path.Combine(AppPaths.ToolConfigDir("live2d"), "config.json");
            if (!File.Exists(legacyPath)) return;

            using var document = JsonDocument.Parse(File.ReadAllText(legacyPath), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            var key = ReadString(root, "aiApiKeyProtected");
            if (string.IsNullOrWhiteSpace(key)) return;

            config.ApiKeyProtected = key;
            var baseUrl = ReadString(root, "aiBaseUrl");
            if (!string.IsNullOrWhiteSpace(baseUrl)) config.BaseUrl = baseUrl;
            var model = ReadString(root, "aiModel");
            if (!string.IsNullOrWhiteSpace(model)) config.Model = model;
            var thinking = ReadString(root, "aiThinkingLevel");
            if (!string.IsNullOrWhiteSpace(thinking)) config.ThinkingLevel = thinking;
            if (root.TryGetProperty("aiMaxTokens", out var maxTokens) && maxTokens.TryGetInt32(out var value))
                config.MaxTokens = Math.Clamp(value, 1, 32768);
            config.Enabled = true;
            store.SaveNow();
        }
        catch
        {
            // 迁移失败不影响新配置使用；用户可以在设置里重新填。
        }
    }

    private static string ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element)) return "";
        return element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : "";
    }
}
