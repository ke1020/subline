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

    public HttpLlmClient(HttpClient http, LlmOptions options, ISecretStore secrets)
    {
        _http = http;
        _options = options;
        _secrets = secrets;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        var apiKey = _secrets.GetSecret(_options.ApiKeyEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException($"未配置大模型密钥：请设置环境变量 {_options.ApiKeyEnvironmentVariable}");
        }

        var messages = new List<Dictionary<string, string>>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new Dictionary<string, string> { ["role"] = "system", ["content"] = request.SystemPrompt });
        }

        messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = request.UserPrompt });

        var body = new Dictionary<string, object?>
        {
            ["model"] = _options.Model,
            ["temperature"] = _options.Temperature,
            ["messages"] = messages
        };

        var payload = JsonSerializer.Serialize(body);
        var attempts = Math.Max(1, _options.MaxRetries + 1);

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            try
            {
                using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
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
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < attempts)
            {
                await DelayAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new HttpRequestException("大模型调用失败：已重试至上限");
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