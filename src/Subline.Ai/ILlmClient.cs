namespace Subline.Ai;

public sealed record LlmRequest(
    string UserPrompt,
    string? SystemPrompt = null,
    double? Temperature = null,
    bool JsonMode = false);

public sealed record LlmResponse(string Content, string? Model);

public interface ILlmClient
{
    /// <summary>
    /// 用本机翻译模型完成一次推理。<paramref name="profileId"/> 必须是 <c>local:&lt;模型 id&gt;</c>，
    /// 由 <see cref="LlmClientRouter"/> 解析成本机 llama-server 请求。
    /// </summary>
    Task<LlmResponse> CompleteAsync(LlmRequest request, string profileId,
        CancellationToken cancellationToken = default);
}
