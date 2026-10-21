using Microsoft.Extensions.DependencyInjection;
using Subline.Ai.Models;
using Subline.Core;

namespace Subline.Ai;

public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddSublineAi(this IServiceCollection services,
        Action<LlmOptions>? configure = null, Action<NetworkOptions>? configureNetwork = null)
    {
        var options = new LlmOptions();
        configure?.Invoke(options);

        var network = new NetworkOptions();
        configureNetwork?.Invoke(network);

        services.AddSingleton(options);
        services.AddSingleton(network);
        services.AddSingleton<ISecretStore, EnvironmentSecretStore>();
        services.AddSingleton<IModelInstaller, ModelInstaller>();
        services.AddHttpClient<ILlmClient, HttpLlmClient>(client =>
            {
                client.BaseAddress = new Uri(options.Endpoint.TrimEnd('/') + "/");
                client.Timeout = options.Timeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => ProxyFactory.CreateHandler(network));

        return services;
    }
}