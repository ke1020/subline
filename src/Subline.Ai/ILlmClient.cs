namespace Subline.Ai;

public sealed record LlmRequest(
    string UserPrompt,
    string? SystemPrompt = null,
    double? Temperature = null,
    bool JsonMode = false);

public sealed record LlmResponse(string Content, string? Model);

public interface ILlmClient
{
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);

    Task<LlmResponse> CompleteAsync(LlmRequest request, string profileId,
        CancellationToken cancellationToken = default);
}