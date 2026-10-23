using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Subline.Core;

namespace Subline.Ai;

public sealed class HttpLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly LlmOptions _options;
    private readonly ISecretStore _secrets;
    private readonly ILlmProfileStore _profiles;

    public HttpLlmClient(HttpClient http, LlmOptions options, ISecretStore secrets, ILlmProfileStore profiles)
    {
        _http = http;
        _options = options;
        _secrets = secrets;
        _profiles = profiles;
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        => CompleteCoreAsync(request, null, cancellationToken);

    public Task<LlmResponse> CompleteAsync(LlmRequest request, string profileId,
        CancellationToken cancellationToken = default)
        => CompleteCoreAsync(request, profileId, cancellationToken);

    private async Task<LlmResponse> CompleteCoreAsync(LlmRequest request, string? profileId,
        CancellationToken cancellationToken)
    {
        var profile = ResolveProfile(profileId);
        var apiKey = ResolveKey(profile);

        var messages = new List<Dictionary<string, string>>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new Dictionary<string, string> { ["role"] = "system", ["content"] = request.SystemPrompt });
        }

        messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = request.UserPrompt });

        var body = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(profile.Model) ? _options.Model : profile.Model,
            ["temperature"] = request.Temperature ?? _options.Temperature,
            ["messages"] = messages
        };

        if (request.JsonMode)
        {
            body["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };
        }

        var thinkingKey = _options.DisableThinking ? ResolveThinkingKey(profile) : null;
        if (thinkingKey is not null)
        {
            body[thinkingKey] = thinkingKey == "enable_thinking"
                ? false
                : new Dictionary<string, string> { ["type"] = "disabled" };
        }

        var jsonMode = request.JsonMode;
        var url = BuildUri(profile);
        var attempts = Math.Max(1, _options.MaxRetries + 1);

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var payload = JsonSerializer.Serialize(body);
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            try
            {
                using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.BadRequest && thinkingKey is not null
                        && body.Remove(thinkingKey))
                    {
                        thinkingKey = null;
                        continue;
                    }

                    if (response.StatusCode == HttpStatusCode.BadRequest && jsonMode
                        && body.Remove("response_format"))
                    {
                        jsonMode = false;
                        continue;
                    }

                    if (IsRetryable(response.StatusCode) && attempt < attempts)
                    {
                        await DelayAsync(attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    throw new HttpRequestException(
                        $"大模型接口返回 {(int)response.StatusCode}：{Truncate(error)}");
                }

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ParseResponse(json);
            }
            catch (HttpRequestException) when (attempt < attempts)
            {
                await DelayAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"大模型在 {_options.Timeout.TotalSeconds:0} 秒内未响应", ex);
            }
        }

        throw new HttpRequestException("大模型调用失败：已重试至上限");
    }

    private LlmProviderProfile ResolveProfile(string? profileId)
    {
        if (!string.IsNullOrWhiteSpace(profileId))
        {
            return _profiles.Find(profileId)
                   ?? throw new InvalidOperationException($"未找到远程模型配置：{profileId}");
        }

        return _profiles.Active ?? new LlmProviderProfile
        {
            Id = LlmSecrets.DefaultProfileId,
            Name = _options.Model,
            Endpoint = _options.Endpoint,
            Model = _options.Model
        };
    }

    private string ResolveKey(LlmProviderProfile profile)
    {
        var apiKey = _secrets.GetSecret(LlmSecrets.For(profile.Id));
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            apiKey = _secrets.GetSecret(_options.ApiKeyEnvironmentVariable);
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"未配置大模型密钥：请在「模型管理 → 远程 API」中填写 {profile.Name} 的 API Key");
        }

        return apiKey;
    }

    private static Uri BuildUri(LlmProviderProfile profile)
    {
        var endpoint = (profile.Endpoint ?? string.Empty).Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"远程模型接口地址无效：{endpoint}");
        }

        var trimmed = endpoint.TrimEnd('/');
        return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? new Uri(trimmed)
            : new Uri(trimmed + "/chat/completions");
    }

    private static string? ResolveThinkingKey(LlmProviderProfile profile)
    {
        var endpoint = profile.Endpoint ?? string.Empty;
        var model = profile.Model ?? string.Empty;

        if (endpoint.Contains("dashscope", StringComparison.OrdinalIgnoreCase)
            || model.Contains("qwen", StringComparison.OrdinalIgnoreCase))
        {
            return "enable_thinking";
        }

        if (endpoint.Contains("deepseek", StringComparison.OrdinalIgnoreCase)
            || model.Contains("deepseek", StringComparison.OrdinalIgnoreCase)
            || endpoint.Contains("volces", StringComparison.OrdinalIgnoreCase)
            || endpoint.Contains("ark.cn", StringComparison.OrdinalIgnoreCase))
        {
            return "thinking";
        }

        return null;
    }

    private static LlmResponse ParseResponse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        var model = root.TryGetProperty("model", out var modelElement) ? modelElement.GetString() : null;
        return new LlmResponse(content, model);
    }

    private static bool IsRetryable(HttpStatusCode statusCode)
        => (int)statusCode >= 500 || statusCode == HttpStatusCode.RequestTimeout || statusCode == HttpStatusCode.TooManyRequests;

    private static Task DelayAsync(int attempt, CancellationToken cancellationToken)
        => Task.Delay(TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt - 1)), cancellationToken);

    private static string Truncate(string value, int maxLength = 400)
        => value.Length <= maxLength ? value : value[..maxLength];
}