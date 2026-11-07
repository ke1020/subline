using Microsoft.Extensions.DependencyInjection;
using Subline.Ai.Engine;
using Subline.Ai.Llm;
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
        // 引擎注册表：crispasr（识别 + 多数配音）与 audio.cpp（Ming 3.0 TTS 等），
        // 清单/安装器/定位器全部按 EngineSpec 参数化，新增引擎不需要改 DI。
        services.AddSingleton(provider => new EngineCatalog(provider.GetRequiredService<NetworkOptions>()));
        services.AddSingleton<CrispAsrTtsHost>();
        services.AddSingleton<AudioCppTtsHost>();
        services.AddSingleton<ICrispAsrTtsHost, TtsHostRouter>();
        services.AddSingleton<ITtsService, TtsSynthesisService>();
        services.AddHttpClient<HttpLlmClient>(client =>
            {
                client.Timeout = options.Timeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => ProxyFactory.CreateHandler(network));

        // 本地模型（llama.cpp）与远程平台共用 ILlmClient：local: 前缀走本机进程，其余走上面的 HTTP 客户端。
        services.AddSingleton<ILocalLlmHost, LlamaServerHost>();
        services.AddSingleton<ILlmClient, LlmClientRouter>();

        // TTS / 本地翻译 server 都是本地进程，推理可能持续数分钟，超时交给 CancellationToken 控制。
        services.AddHttpClient(nameof(CrispAsrTtsHost), client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(nameof(AudioCppTtsHost), client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(nameof(LlamaServerHost), client => client.Timeout = Timeout.InfiniteTimeSpan);

        return services;
    }
}