using Subline.Ai;
using Subline.Core;

namespace Subline.Services;

public sealed class SettingsLlmProfileStore : ILlmProfileStore
{
    private static readonly LlmProviderProfile[] Seeds =
    {
        new()
        {
            Id = "deepseek",
            Name = "DeepSeek",
            Endpoint = "https://api.deepseek.com/v1",
            Model = "deepseek-chat"
        },
        new()
        {
            Id = "openai",
            Name = "OpenAI",
            Endpoint = "https://api.openai.com/v1",
            Model = "gpt-4o-mini"
        },
        new()
        {
            Id = "dashscope",
            Name = "阿里云百炼",
            Endpoint = "https://dashscope.aliyuncs.com/compatible-mode/v1",
            Model = "qwen-plus"
        }
    };

    private readonly ISettingsStore _settings;
    private IReadOnlyList<LlmProviderProfile> _profiles = Array.Empty<LlmProviderProfile>();
    private LlmProviderProfile? _active;

    public SettingsLlmProfileStore(ISettingsStore settings)
    {
        _settings = settings;
        Reload();
    }

    public IReadOnlyList<LlmProviderProfile> Profiles => _profiles;

    public LlmProviderProfile? Active => _active;

    public LlmProviderProfile? Find(string id)
        => _profiles.FirstOrDefault(profile => string.Equals(profile.Id, id, StringComparison.Ordinal));

    public void Reload()
    {
        var stored = _settings.Current.ApiProviders;
        var source = stored is { Count: > 0 } ? stored : Seeds.Select(Clone).ToList();

        var profiles = new List<LlmProviderProfile>();
        foreach (var profile in source)
        {
            if (string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name))
            {
                continue;
            }

            if (profiles.Any(existing => string.Equals(existing.Id, profile.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            profiles.Add(profile);
        }

        if (profiles.Count == 0)
        {
            profiles.AddRange(Seeds.Select(Clone));
        }

        _profiles = profiles;
        var activeId = _settings.Current.ActiveApiProviderId;
        _active = profiles.FirstOrDefault(profile => string.Equals(profile.Id, activeId, StringComparison.Ordinal))
                  ?? profiles[0];
    }

    public void Save(IReadOnlyList<LlmProviderProfile> profiles, string? activeId)
    {
        _settings.Current.ApiProviders = profiles.Select(Clone).ToList();
        _settings.Current.ActiveApiProviderId = activeId;
        _settings.Save();
        Reload();
    }

    private static LlmProviderProfile Clone(LlmProviderProfile profile) => new()
    {
        Id = profile.Id,
        Name = profile.Name,
        Endpoint = profile.Endpoint,
        Model = profile.Model
    };
}