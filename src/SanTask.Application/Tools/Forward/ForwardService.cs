using System.Net.Http.Headers;
using System.Text;
using CoreFrameWebAPI.Abstractions;
using Microsoft.Extensions.Logging;
using SanTask.Application.Tools.Common;

namespace SanTask.Application.Tools.Forward;

/// <summary>转发请求参数（与 Demo HttpClientDemo.Models.ForwardRequest 一致）</summary>
public class ForwardRequest
{
    /// <summary>目标 URL</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>HTTP 方法（GET/POST/PUT/DELETE 等），默认 GET</summary>
    public string Method { get; set; } = "GET";

    /// <summary>请求头</summary>
    public Dictionary<string, string> Headers { get; set; }

    /// <summary>请求体（原始字符串，如 JSON）</summary>
    public string Body { get; set; }

    /// <summary>请求体的 Content-Type，默认 application/json；SOAP 用 text/xml; charset=utf-8</summary>
    public string ContentType { get; set; }
}

/// <summary>转发响应结果</summary>
public class ForwardResponse
{
    public int StatusCode { get; set; }
    public Dictionary<string, string> ResponseHeaders { get; set; } = new();
    public string Content { get; set; }
}

public enum ForwardOutcomeKind
{
    Ok,
    InvalidUrl,
    UpstreamFailed,
    Timeout
}

public class ForwardOutcome
{
    public ForwardOutcomeKind Kind { get; set; }
    public string Message { get; set; }
    public ForwardResponse Response { get; set; }
}

public interface IForwardService
{
    Task<ForwardOutcome> SendAsync(ForwardRequest request);
}

/// <summary>
/// HTTP 转发服务（语义与 Demo HttpClientDemo.Controllers.ForwardController 一致）。
/// </summary>
public class ForwardService : IForwardService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ForwardService> _logger;

    public ForwardService(IHttpClientFactory httpClientFactory, ILogger<ForwardService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<ForwardOutcome> SendAsync(ForwardRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Url) ||
            !Uri.TryCreate(request.Url, UriKind.Absolute, out var targetUri) ||
            (targetUri.Scheme != Uri.UriSchemeHttp && targetUri.Scheme != Uri.UriSchemeHttps))
        {
            ToolLog.Info("Forward", "Send", $"非法 URL: {request?.Url}");
            return new ForwardOutcome
            {
                Kind = ForwardOutcomeKind.InvalidUrl,
                Message = "Url 无效，必须是 http:// 或 https:// 开头的绝对地址"
            };
        }

        var client = _httpClientFactory.CreateClient("Forward");
        var method = string.IsNullOrWhiteSpace(request.Method) ? "GET" : request.Method.Trim().ToUpperInvariant();

        using var httpRequest = new HttpRequestMessage(new HttpMethod(method), targetUri);

        string contentType = request.ContentType;
        if (request.Headers != null)
        {
            foreach (var (key, value) in request.Headers)
            {
                if (key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    contentType = value;
                    continue;
                }
                httpRequest.Headers.TryAddWithoutValidation(key, value);
            }
        }

        if (!string.IsNullOrEmpty(request.Body) &&
            httpRequest.Method != HttpMethod.Get &&
            httpRequest.Method != HttpMethod.Head)
        {
            var content = new StringContent(request.Body, Encoding.UTF8);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(
                string.IsNullOrWhiteSpace(contentType) ? "application/json" : contentType);
            httpRequest.Content = content;
        }

        try
        {
            _logger.LogInformation("转发请求: {Method} {Url}", httpRequest.Method, request.Url);

            using var response = await client.SendAsync(httpRequest);

            var result = new ForwardResponse
            {
                StatusCode = (int)response.StatusCode,
                Content = await response.Content.ReadAsStringAsync()
            };

            foreach (var (key, values) in response.Headers)
            {
                result.ResponseHeaders[key] = string.Join(", ", values);
            }
            foreach (var (key, values) in response.Content.Headers)
            {
                result.ResponseHeaders[key] = string.Join(", ", values);
            }

            ToolLog.Info("Forward", "Send", $"{method} {request.Url} => HTTP {result.StatusCode}");
            return new ForwardOutcome { Kind = ForwardOutcomeKind.Ok, Response = result };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "请求目标 URL 失败: {Url}", request.Url);
            ToolLog.Error("Forward", "Send", ex);
            return new ForwardOutcome
            {
                Kind = ForwardOutcomeKind.UpstreamFailed,
                Message = $"请求目标 URL 失败: {ex.Message}"
            };
        }
        catch (OperationCanceledException)
        {
            ToolLog.Info("Forward", "Send", $"{method} {request.Url} => 超时");
            return new ForwardOutcome
            {
                Kind = ForwardOutcomeKind.Timeout,
                Message = "请求目标 URL 超时"
            };
        }
    }
}