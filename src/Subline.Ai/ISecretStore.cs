namespace Subline.Ai;

public interface ISecretStore
{
    string? GetSecret(string name);

    bool HasSecret(string name);

    void SetSecret(string name, string value);

    void DeleteSecret(string name);
}

public sealed class EnvironmentSecretStore : ISecretStore
{
    public string? GetSecret(string name)
        => string.IsNullOrWhiteSpace(name) ? null : Environment.GetEnvironmentVariable(name);

    public bool HasSecret(string name) => !string.IsNullOrWhiteSpace(GetSecret(name));

    public void SetSecret(string name, string value)
        => throw new NotSupportedException("环境变量密钥存储只读。");

    public void DeleteSecret(string name)
        => throw new NotSupportedException("环境变量密钥存储只读。");
}

public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public string? GetSecret(string name)
        => _secrets.TryGetValue(name, out var value) ? value : null;

    public bool HasSecret(string name)
        => _secrets.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value);

    public void SetSecret(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        _secrets[name] = value;
    }

    public void DeleteSecret(string name) => _secrets.Remove(name);
}