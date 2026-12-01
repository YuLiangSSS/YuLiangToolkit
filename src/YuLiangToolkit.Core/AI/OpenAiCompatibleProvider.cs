using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace YuLiangToolkit.Core.AI;

/// <summary>
/// OpenAI Chat Completions 兼容协议的通用客户端（DeepSeek 官方 / OpenAI / 各类中转 / 本地兼容服务）。
///
/// <para><b>接口事实</b>：<c>POST {baseUrl}/chat/completions</c>、
/// <c>Authorization: Bearer &lt;key&gt;</c>、请求体 <c>{model, messages, max_tokens, stream:false}</c>；
/// 思考开关用 <c>{"thinking":{"type":"enabled"|"disabled"}}</c>（DeepSeek 扩展），
/// 打开时带 <c>reasoning_effort</c> 且不发 <c>temperature</c>；关闭时发 temperature。
/// 结构化输出用 <c>response_format={"type":"json_object"}</c>。</para>
///
/// <para><b>可扩展性</b>：构造函数可注入 <see cref="HttpMessageHandler"/>（自检用假 handler）；
/// 其他协议只需实现 <see cref="IAiProvider"/> 并注册到 <see cref="AiRuntime.RegisterProvider"/>，
/// 上层的工具 / 设置页不用改。</para>
/// </summary>
public sealed class OpenAiCompatibleProvider : IAiProvider
{
    /// <summary>对话端点路径。</summary>
    public const string ChatCompletionsPath = "/chat/completions";

    private const int MaxErrorDetailLength = 160;
    private const int MaxRawContentLength = 800;

    private readonly HttpClient _http;
    private bool _disposed;

    /// <summary>创建客户端；<paramref name="handler"/> 留空走默认网络栈（自检可注入假 handler）。</summary>
    public OpenAiCompatibleProvider(HttpMessageHandler? handler = null)
    {
        _http = handler is null
            ? new HttpClient()
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    /// <inheritdoc />
    public string Id => AiProviderIds.OpenAiCompatible;

    /// <summary>整段请求体（自检断言字段用）。</summary>
    public string BuildRequestBody(AiProviderOptions options, IReadOnlyList<AiChatTurn>? messages)
    {
        options ??= new AiProviderOptions();
        var model = string.IsNullOrWhiteSpace(options.Model) ? AiDefaults.DefaultModel : options.Model.Trim();
        var maxTokens = Math.Clamp(options.MaxTokens, 1, 32768);
        var thinkingEnabled = AiThinkingLevels.IsThinkingEnabled(options.Thinking);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            writer.WriteStartObject();
            writer.WriteString("model", model);

            writer.WritePropertyName("messages");
            writer.WriteStartArray();
            foreach (var turn in messages ?? Array.Empty<AiChatTurn>())
            {
                if (turn is null) continue;
                writer.WriteStartObject();
                writer.WriteString("role", NormalizeRole(turn.Role));
                writer.WriteString("content", turn.Text ?? "");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteNumber("max_tokens", maxTokens);
            writer.WriteBoolean("stream", false);

            // DeepSeek 的思考开关是扩展字段；OpenAI 等严格服务在关闭思考时不要发它。
            // 默认地址是 DeepSeek，所以默认行为不变；自定义中转按是否 deepseek 域名 / 是否主动开思考判断。
            var writeThinkingField = (options.BaseUrl ?? "").Contains("deepseek", StringComparison.OrdinalIgnoreCase)
                                     || thinkingEnabled;
            if (writeThinkingField)
            {
                writer.WritePropertyName("thinking");
                writer.WriteStartObject();
                writer.WriteString("type", thinkingEnabled ? "enabled" : "disabled");
                writer.WriteEndObject();
            }

            if (thinkingEnabled)
            {
                var effort = AiThinkingLevels.ToReasoningEffort(options.Thinking);
                if (effort.Length > 0) writer.WriteString("reasoning_effort", effort);
            }
            else
            {
                writer.WriteNumber("temperature", Math.Clamp(options.Temperature, 0, 2));
            }

            if (options.JsonOutput)
            {
                writer.WritePropertyName("response_format");
                writer.WriteStartObject();
                writer.WriteString("type", "json_object");
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <inheritdoc />
    public async Task<AiChatResult> ChatAsync(AiProviderOptions options, IReadOnlyList<AiChatTurn> messages,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) return AiChatResult.Fail("客户端已释放");
        options ??= new AiProviderOptions();
        if (!options.IsUsable) return AiChatResult.Fail("还没在主页设置 → AI 设置里填写 API Key");

        var body = BuildRequestBody(options, messages);
        return await SendCoreAsync(options, body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>解析服务端返回 JSON（含 usage token 统计）；供自检直接调用。</summary>
    public AiChatResult ParseResponse(string? responseJson)
    {
        var json = responseJson ?? "";
        if (string.IsNullOrWhiteSpace(json)) return AiChatResult.Fail("服务返回了空内容");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException)
        {
            return AiChatResult.Fail("服务返回的不是合法 JSON，无法解析", TrimRaw(json));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return AiChatResult.Fail("服务返回的 JSON 格式不对（不是对象）", TrimRaw(json));

            if (root.TryGetProperty("error", out var error))
            {
                var message = ReadErrorMessage(error);
                return AiChatResult.Fail(string.IsNullOrWhiteSpace(message) ? "服务返回错误（未说明原因）" : message, TrimRaw(json));
            }

            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
                return AiChatResult.Fail("服务返回里没有 choices（可能被限流或过滤）", TrimRaw(json));

            var first = choices[0];
            var content = first.TryGetProperty("message", out var messageElement) ? ReadContent(messageElement) : null;
            if (content is null && first.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                content = textElement.GetString();

            var promptTokens = 0;
            var completionTokens = 0;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var prompt) && prompt.TryGetInt32(out var promptValue))
                    promptTokens = Math.Max(0, promptValue);
                if (usage.TryGetProperty("completion_tokens", out var completion) && completion.TryGetInt32(out var completionValue))
                    completionTokens = Math.Max(0, completionValue);
            }

            var model = root.TryGetProperty("model", out var modelElement) && modelElement.ValueKind == JsonValueKind.String
                ? modelElement.GetString() ?? ""
                : "";

            if (string.IsNullOrWhiteSpace(content))
            {
                return new AiChatResult
                {
                    Ok = false,
                    PromptTokens = promptTokens,
                    CompletionTokens = completionTokens,
                    Error = promptTokens > 0
                        ? "模型没有返回可见内容（可能触发了内容过滤），请换个说法再试"
                        : "模型返回的内容是空的，请稍后再试",
                    RawContent = TrimRaw(json),
                    Model = model,
                };
            }

            return new AiChatResult
            {
                Ok = true,
                Text = content.Trim(),
                PromptTokens = promptTokens,
                CompletionTokens = completionTokens,
                RawContent = TrimRaw(json),
                Model = model,
            };
        }
    }

    /// <summary>测试连通性：发一条极短请求，返回耗时与回复摘要。</summary>
    public async Task<AiTestResult> TestAsync(AiProviderOptions options, CancellationToken cancellationToken = default)
    {
        if (_disposed) return new AiTestResult { Ok = false, Message = "客户端已释放" };
        if (options is null || !options.IsUsable)
            return new AiTestResult { Ok = false, Message = "还没填 API Key：请先在主页设置 → AI 设置里填写" };

        var testOptions = new AiProviderOptions
        {
            ApiKey = options.ApiKey,
            BaseUrl = options.BaseUrl,
            Model = options.Model,
            Thinking = AiThinkingLevel.Off,
            MaxTokens = 16,
            Temperature = options.Temperature,
            TimeoutSeconds = options.TimeoutSeconds,
            JsonOutput = false,
        };

        var messages = new[]
        {
            AiChatTurn.System("你是连通性测试助手，只回复指定的两个字，不要多说。"),
            AiChatTurn.User("只回复两个字：正常"),
        };

        var watch = Stopwatch.StartNew();
        var result = await ChatAsync(testOptions, messages, cancellationToken).ConfigureAwait(false);
        watch.Stop();
        if (!result.Ok)
            return new AiTestResult { Ok = false, Message = "连接失败：" + result.Error, LatencyMs = (int)watch.ElapsedMilliseconds };

        var summary = result.Text.Length <= 30 ? result.Text : result.Text[..30] + "…";
        var model = string.IsNullOrWhiteSpace(testOptions.Model) ? AiDefaults.DefaultModel : testOptions.Model.Trim();
        return new AiTestResult
        {
            Ok = true,
            Message = $"连接成功：模型 {model}，往返 {watch.ElapsedMilliseconds} 毫秒，回复「{summary}」",
            LatencyMs = (int)watch.ElapsedMilliseconds,
        };
    }

    /// <summary>把 401 / 402 / 429 / 5xx 等 HTTP 错误翻译成中文提示（自检可直接调）。</summary>
    public static string MapHttpError(HttpStatusCode statusCode, string? responseBody = null)
    {
        var code = (int)statusCode;
        var detail = ReadErrorDetail(responseBody);
        var tail = string.IsNullOrWhiteSpace(detail) ? "" : "（" + detail + "）";
        return statusCode switch
        {
            HttpStatusCode.Unauthorized => "API Key 无效或已失效（401），请在主页设置 → AI 设置里重新填写" + tail,
            HttpStatusCode.PaymentRequired => "AI 账户余额不足（402），充值后再试" + tail,
            HttpStatusCode.Forbidden => "没有访问权限（403），请检查 API Key 或模型名" + tail,
            HttpStatusCode.TooManyRequests => "请求太频繁（429），稍等一会儿再试" + tail,
            HttpStatusCode.BadRequest => "请求参数有误（400）" + tail,
            HttpStatusCode.NotFound => "接口地址不对（404），请检查 BaseUrl 是否包含正确的 API 根地址" + tail,
            _ when code >= 500 => $"AI 服务繁忙（{code}），稍后再试" + tail,
            _ => $"请求失败（{code}）" + tail,
        };
    }

    /// <summary>去掉末尾斜杠；空值回默认；没写协议时自动补 https。</summary>
    public static string NormalizeBaseUrl(string? baseUrl)
    {
        var value = (baseUrl ?? "").Trim();
        if (value.Length == 0) value = AiDefaults.DefaultBaseUrl;
        value = value.TrimEnd('/');
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            value = "https://" + value;
        return value;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _http.Dispose(); } catch { /* 退出流程忽略 */ }
    }

    // ---------- 内部实现 ----------

    private async Task<AiChatResult> SendCoreAsync(AiProviderOptions options, string body, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 5, 300));
        var requestUri = NormalizeBaseUrl(options.BaseUrl) + ChatCompletionsPath;
        var key = options.ApiKey.Trim();

        Exception? lastError = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                try { await Task.Delay(900, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);

                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                    .ConfigureAwait(false);
                var responseText = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    return AiChatResult.Fail(MapHttpError(response.StatusCode, responseText), TrimRaw(responseText));

                return ParseResponse(responseText);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lastError = new TimeoutException($"请求超时（{timeout.TotalSeconds:0} 秒没收到响应），网络可能不稳定");
            }
            catch (HttpRequestException ex)
            {
                lastError = new HttpRequestException("网络不通（HTTP 请求失败）：" + ex.Message, ex);
            }
            catch (IOException ex)
            {
                lastError = new IOException("网络不通（连接被中断）：" + ex.Message, ex);
            }
        }

        return AiChatResult.Fail(lastError?.Message ?? "网络请求失败");
    }

    private static string NormalizeRole(string? role)
    {
        var value = (role ?? "").Trim().ToLowerInvariant();
        return value switch
        {
            "system" => "system",
            "assistant" => "assistant",
            "user" => "user",
            _ => "user",
        };
    }

    private static string? ReadContent(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object) return null;
        if (!message.TryGetProperty("content", out var content)) return null;
        switch (content.ValueKind)
        {
            case JsonValueKind.String:
                return content.GetString();
            case JsonValueKind.Array:
                var builder = new StringBuilder();
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(part.GetString());
                    }
                    else if (part.ValueKind == JsonValueKind.Object &&
                             part.TryGetProperty("text", out var text) &&
                             text.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(text.GetString());
                    }
                }
                return builder.ToString();
            default:
                return null;
        }
    }

    private static string ReadErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String) return error.GetString() ?? "";
        if (error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.String)
            return message.GetString() ?? "";
        return "";
    }

    private static string ReadErrorDetail(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error))
            {
                var message = ReadErrorMessage(error);
                if (message.Length > 0) return TrimTo(message, MaxErrorDetailLength);
            }
        }
        catch (JsonException)
        {
            // 不是 JSON：下面按原文摘要处理
        }

        return TrimTo(body, MaxErrorDetailLength);
    }

    private static string TrimTo(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    private static string TrimRaw(string? text)
        => text is null ? "" : (text.Length <= MaxRawContentLength ? text : text[..MaxRawContentLength] + "…");
}
