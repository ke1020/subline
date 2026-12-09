namespace Subline.Ai;

/// <summary>
/// 单次本地推理请求。只发 user 消息：翻译模型（如 Hy-MT3）依赖自带的对话模板，
/// 不需要额外的 system 提示词。
/// </summary>
public sealed record LlmRequest(
    string UserPrompt,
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
