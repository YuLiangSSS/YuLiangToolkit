using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace YuLiangToolkit.Core.AI;

/// <summary>一条联网搜索结果（标题 / 链接 / 摘要）。</summary>
public sealed record AiWebSearchResult(string Title, string Url, string Snippet);

/// <summary>
/// 联网搜索抽象：工具只依赖这个接口，以后可以换成 Bing / Google / 自建搜索服务，
/// 只要实现 <see cref="SearchAsync"/> 并赋给 <see cref="AiWebSearch.Provider"/> 即可。
/// </summary>
public interface IAiWebSearchProvider
{
    /// <summary>Provider 名称（日志 / 排错用）。</summary>
    string Name { get; }

    /// <summary>搜索关键词，返回若干条摘要；失败返回空列表（不抛异常）。</summary>
    Task<IReadOnlyList<AiWebSearchResult>> SearchAsync(string query, int maxResults, CancellationToken cancellationToken = default);
}

/// <summary>
/// 内置的轻量联网搜索（Bing 中文 + DuckDuckGo 兜底，无需 API Key）。
/// <para>只用于给 AI 补充「这个文件夹名是什么软件」这类公开信息，不抓登录页 / 个人数据。</para>
/// </summary>
public static class AiWebSearch
{
    private static IAiWebSearchProvider _provider =
        new FallbackWebSearchProvider(new BingWebSearchProvider(), new DuckDuckGoWebSearchProvider());

    /// <summary>当前使用的搜索 Provider（可替换；设为 null 恢复默认）。</summary>
    public static IAiWebSearchProvider Provider
    {
        get => _provider;
        set => _provider = value ?? new FallbackWebSearchProvider(new BingWebSearchProvider(), new DuckDuckGoWebSearchProvider());
    }

    /// <summary>
    /// 搜索并把结果拼成给模型看的紧凑上下文；没有结果 / 网络失败返回空串。
    /// 永远不抛异常，AI 分析功能不会因为搜索失败而中断。
    /// </summary>
    public static async Task<string> BuildContextAsync(string? query, int maxResults = 4, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return "";
        try
        {
            var results = await Provider.SearchAsync(query.Trim(), Math.Clamp(maxResults, 1, 8), cancellationToken)
                .ConfigureAwait(false);
            if (results.Count == 0) return "";

            var builder = new StringBuilder();
            for (var i = 0; i < results.Count; i++)
            {
                var item = results[i];
                builder.Append(i + 1).Append(". ").Append(item.Title);
                if (!string.IsNullOrWhiteSpace(item.Snippet)) builder.Append(" — ").Append(item.Snippet);
                if (!string.IsNullOrWhiteSpace(item.Url)) builder.Append(" (").Append(item.Url).Append(')');
                builder.AppendLine();
            }
            return builder.ToString().TrimEnd();
        }
        catch
        {
            return "";
        }
    }
}

/// <summary>多 Provider 顺序兜底：第一个有结果的用第一个，失败 / 空结果自动换下一个。</summary>
public sealed class FallbackWebSearchProvider : IAiWebSearchProvider
{
    private readonly IReadOnlyList<IAiWebSearchProvider> _providers;

    /// <summary>按顺序尝试的搜索源。</summary>
    public FallbackWebSearchProvider(params IAiWebSearchProvider[] providers)
    {
        _providers = providers?.Where(provider => provider is not null).ToList() ?? new List<IAiWebSearchProvider>();
    }

    /// <inheritdoc />
    public string Name => string.Join(" / ", _providers.Select(provider => provider.Name));

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiWebSearchResult>> SearchAsync(string query, int maxResults,
        CancellationToken cancellationToken = default)
    {
        foreach (var provider in _providers)
        {
            var results = await provider.SearchAsync(query, maxResults, cancellationToken).ConfigureAwait(false);
            if (results.Count > 0) return results;
        }
        return Array.Empty<AiWebSearchResult>();
    }
}

/// <summary>Bing 中文网页搜索（无 API Key；解析失败时安静返回空列表）。</summary>
public sealed class BingWebSearchProvider : IAiWebSearchProvider
{
    /// <summary>搜索地址（中文站，国内访问通常比 DuckDuckGo 稳）。</summary>
    public const string Endpoint = "https://cn.bing.com/search";

    private readonly HttpClient _http;

    /// <summary>创建搜索客户端；<paramref name="handler"/> 供自检注入假 handler。</summary>
    public BingWebSearchProvider(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(12);
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        }
    }

    /// <inheritdoc />
    public string Name => "Bing";

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiWebSearchResult>> SearchAsync(string query, int maxResults,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<AiWebSearchResult>();
        try
        {
            var url = Endpoint + "?q=" + Uri.EscapeDataString(query.Trim());
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Array.Empty<AiWebSearchResult>();
            var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseHtml(html, Math.Clamp(maxResults, 1, 8));
        }
        catch
        {
            return Array.Empty<AiWebSearchResult>();
        }
    }

    /// <summary>解析 Bing 搜索结果页（纯函数，自检可测）。</summary>
    public static IReadOnlyList<AiWebSearchResult> ParseHtml(string? html, int maxResults)
    {
        var result = new List<AiWebSearchResult>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        var blockRegex = new Regex("<li\\b[^>]*class=\"[^\"]*b_algo[^\"]*\"[^>]*>(?<body>.*?)</li>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var linkRegex = new Regex("<h2[^>]*>\\s*<a\\b[^>]*href=\"(?<url>[^\"]+)\"[^>]*>(?<title>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var snippetRegex = new Regex("<p\\b[^>]*>(?<snippet>.*?)</p>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        foreach (Match block in blockRegex.Matches(html))
        {
            if (result.Count >= maxResults) break;
            var body = block.Groups["body"].Value;
            var link = linkRegex.Match(body);
            if (!link.Success) continue;
            var title = StripTags(link.Groups["title"].Value);
            if (string.IsNullOrWhiteSpace(title)) continue;
            var snippetMatch = snippetRegex.Match(body);
            var snippet = snippetMatch.Success ? StripTags(snippetMatch.Groups["snippet"].Value) : "";
            result.Add(new AiWebSearchResult(
                WebUtility.HtmlDecode(title).Trim(),
                WebUtility.HtmlDecode(link.Groups["url"].Value).Trim(),
                WebUtility.HtmlDecode(snippet).Trim()));
        }
        return result;
    }

    private static string StripTags(string html)
    {
        var noTags = Regex.Replace(html ?? "", "<.*?>", " ", RegexOptions.Singleline);
        return Regex.Replace(noTags, "\\s+", " ").Trim();
    }
}

/// <summary>DuckDuckGo HTML 搜索实现（无 API Key；解析失败时安静返回空列表）。</summary>
public sealed class DuckDuckGoWebSearchProvider : IAiWebSearchProvider
{
    /// <summary>搜索地址。</summary>
    public const string Endpoint = "https://html.duckduckgo.com/html/";

    private readonly HttpClient _http;

    /// <summary>创建搜索客户端；<paramref name="handler"/> 供自检注入假 handler。</summary>
    public DuckDuckGoWebSearchProvider(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(12);
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        }
    }

    /// <inheritdoc />
    public string Name => "DuckDuckGo";

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiWebSearchResult>> SearchAsync(string query, int maxResults,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<AiWebSearchResult>();
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["q"] = query.Trim(),
            });
            using var response = await _http.PostAsync(Endpoint, content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Array.Empty<AiWebSearchResult>();
            var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseHtml(html, Math.Clamp(maxResults, 1, 8));
        }
        catch
        {
            return Array.Empty<AiWebSearchResult>();
        }
    }

    /// <summary>解析 DuckDuckGo HTML 结果页（纯函数，自检可测）。</summary>
    public static IReadOnlyList<AiWebSearchResult> ParseHtml(string? html, int maxResults)
    {
        var result = new List<AiWebSearchResult>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        var linkRegex = new Regex(
            "<a\\b[^>]*class=\"[^\"]*result__a[^\"]*\"[^>]*>(?<body>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var snippetRegex = new Regex(
            "<(?:a|div)\\b[^>]*class=\"[^\"]*result__snippet[^\"]*\"[^>]*>(?<body>.*?)</(?:a|div)>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var links = linkRegex.Matches(html);
        var snippets = snippetRegex.Matches(html);
        for (var i = 0; i < links.Count && result.Count < maxResults; i++)
        {
            var match = links[i];
            var href = ExtractHref(match.Value);
            var title = StripTags(match.Groups["body"].Value);
            if (string.IsNullOrWhiteSpace(title)) continue;

            var snippet = i < snippets.Count ? StripTags(snippets[i].Groups["body"].Value) : "";
            result.Add(new AiWebSearchResult(WebUtility.HtmlDecode(title).Trim(),
                WebUtility.HtmlDecode(UnwrapRedirect(href)).Trim(),
                WebUtility.HtmlDecode(snippet).Trim()));
        }

        return result;
    }

    private static string ExtractHref(string anchorHtml)
    {
        var match = Regex.Match(anchorHtml, "href=\"(?<href>[^\"]*)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["href"].Value : "";
    }

    private static string UnwrapRedirect(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
        var marker = "uddg=";
        var index = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return url;
        var encoded = url[(index + marker.Length)..];
        var amp = encoded.IndexOf('&');
        if (amp >= 0) encoded = encoded[..amp];
        try { return Uri.UnescapeDataString(encoded); }
        catch { return url; }
    }

    private static string StripTags(string html)
    {
        var noTags = Regex.Replace(html ?? "", "<.*?>", " ", RegexOptions.Singleline);
        return Regex.Replace(noTags, "\\s+", " ").Trim();
    }
}
