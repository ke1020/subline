using Microsoft.Extensions.DependencyInjection;
using Subline.Ai.Engine;
using Subline.Ai.Models;
using Subline.Ai.Speech;
using Subline.Ai.Subtitles;
using Subline.Ai.Tts;
using Subline.Core;

namespace Subline.Ai;

public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddSublineAi(this IServiceCollection services,
        Action<LlmOptions>? configure = null, Action<NetworkOptions>? configureNetwork = null,
        Action<PunctuationOptions>? configurePunctuation = null,
        Action<ModelOptions>? configureModels = null)
    {
        var options = new LlmOptions();
        configure?.Invoke(options);

        var network = new NetworkOptions();
        configureNetwork?.Invoke(network);

        var punctuation = new PunctuationOptions();
        configurePunctuation?.Invoke(punctuation);

        var models = new ModelOptions();
        configureModels?.Invoke(models);

        services.AddSingleton(options);
        services.AddSingleton(network);
        services.AddSingleton(punctuation);
        services.AddSingleton(models);
        services.AddSingleton<PunctuationRestorer>();
        services.AddSingleton<SpeechEnhancer>();
        services.AddSingleton<INormalizedAudioCache, FileNormalizedAudioCache>();
        services.AddSingleton<IAudioNormalizer, CachedAudioNormalizer>();
        services.AddSingleton<ISecretStore, EnvironmentSecretStore>();
        services.AddSingleton<ILlmProfileStore, SingleProfileStore>();
        services.AddSingleton<IModelInstaller>(provider => new ModelInstaller(
            provider.GetRequiredService<NetworkOptions>(), provider.GetRequiredService<ModelOptions>()));
        services.AddSingleton<ITranscriptionService, TranscriptionService>();
        services.AddSingleton<ISubtitleCorrectionService, SubtitleCorrectionService>();
        services.AddSingleton<ICrispAsrTtsHost, CrispAsrTtsHost>();
        services.AddSingleton(_ => CrispAsrManifest.LoadDefault());
        services.AddSingleton(provider => new CrispAsrInstaller(
            provider.GetRequiredService<CrispAsrManifest>(), provider.GetRequiredService<NetworkOptions>()));
        services.AddSingleton<ITtsService, TtsSynthesisService>();
        services.AddHttpClient<ILlmClient, HttpLlmClient>(client =>
            {
                client.Timeout = options.Timeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => ProxyFactory.CreateHandler(network));

        // TTS server 是本地进程，合成可能持续数分钟，超时交给 CancellationToken 控制。
        services.AddHttpClient(nameof(CrispAsrTtsHost), client => client.Timeout = Timeout.InfiniteTimeSpan);

        return services;
    }
}