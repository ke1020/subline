using Subline.Core;

namespace Subline.Ai;

public interface ILlmProfileStore
{
    IReadOnlyList<LlmProviderProfile> Profiles { get; }

    LlmProviderProfile? Active { get; }

    LlmProviderProfile? Find(string id);

    void Reload();

    void Save(IReadOnlyList<LlmProviderProfile> profiles, string? activeId);
}

public static class LlmSecrets
{
    public const string DefaultProfileId = "default";

    public static string For(string providerId) => $"llm.provider.{providerId}";
}

public sealed class SingleProfileStore : ILlmProfileStore
{
    private readonly LlmProviderProfile _profile;

    public SingleProfileStore(LlmOptions options)
    {
        _profile = new LlmProviderProfile
        {
            Id = LlmSecrets.DefaultProfileId,
            Name = options.Model,
            Endpoint = options.Endpoint,
            Model = options.Model
        };
    }

    public IReadOnlyList<LlmProviderProfile> Profiles => new[] { _profile };

    public LlmProviderProfile? Active => _profile;

    public LlmProviderProfile? Find(string id)
        => string.Equals(id, _profile.Id, StringComparison.Ordinal) ? _profile : null;

    public void Reload()
    {
    }

    public void Save(IReadOnlyList<LlmProviderProfile> profiles, string? activeId)
        => throw new NotSupportedException("当前远程模型来源为只读配置。");
}