using Microsoft.Extensions.DependencyInjection;
using Subline.Core;

namespace Subline.Ai;

public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddSublineAi(this IServiceCollection services,
        Action<LlmOptions>? configure = null)
    {
        var options = new LlmOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<ISecretStore, EnvironmentSecretStore>();
        services.AddHttpClient<ILlmClient, HttpLlmClient>(client =>
        {
            client.BaseAddress = new Uri(options.Endpoint.TrimEnd('/') + "/");
            client.Timeout = options.Timeout;
        });

        return services;
    }
}