namespace Subline.Ai;

public interface ISecretStore
{
    string? GetSecret(string name);
}

public sealed class EnvironmentSecretStore : ISecretStore
{
    public string? GetSecret(string name)
        => string.IsNullOrWhiteSpace(name) ? null : Environment.GetEnvironmentVariable(name);
}

public sealed class NullSecretStore : ISecretStore
{
    public string? GetSecret(string name) => null;
}