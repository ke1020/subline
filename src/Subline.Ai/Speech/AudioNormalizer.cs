using Subline.Core.Diagnostics;

namespace Subline.Ai.Speech;

/// <summary>
/// 把任意媒体规整成识别可用的 16 kHz 单声道 float PCM，可选做语音增强。
/// 实现负责尽量复用已有结果，避免每个任务重复解码同一文件。
/// </summary>
public interface IAudioNormalizer
{
    /// <param name="progress">规整阶段进度（0..1），调用方自行映射到整体进度。</param>
    Task<DecodedAudio> NormalizeAsync(string sourcePath, string ffmpegPath, bool enhanceSpeech,
        IProgress<double>? progress, CancellationToken cancellationToken, IDebugTrace? trace = null);
}

/// <summary>解码 / 增强结果都落磁盘缓存，命中时直接读 PCM。</summary>
public sealed class CachedAudioNormalizer : IAudioNormalizer
{
    /// <summary>解码（含读缓存）在一轮规整里占的比重，剩余留给语音增强。</summary>
    private const double DecodeShare = 0.75;

    private readonly SpeechEnhancer _enhancer;
    private readonly INormalizedAudioCache _cache;

    public CachedAudioNormalizer(SpeechEnhancer enhancer, INormalizedAudioCache cache)
    {
        _enhancer = enhancer;
        _cache = cache;
    }

    public async Task<DecodedAudio> NormalizeAsync(string sourcePath, string ffmpegPath, bool enhanceSpeech,
        IProgress<double>? progress, CancellationToken cancellationToken, IDebugTrace? trace = null)
    {
        var rawKey = NormalizedAudioKey.Create(sourcePath, FfmpegPcmDecoder.TargetSampleRate,
            NormalizedAudioKey.RawVariant);

        if (!enhanceSpeech)
        {
            return await LoadRawAsync(rawKey, sourcePath, ffmpegPath, 1d, progress, cancellationToken, trace)
                .ConfigureAwait(false);
        }

        var enhancedKey = NormalizedAudioKey.Create(sourcePath, FfmpegPcmDecoder.TargetSampleRate,
            _enhancer.CacheVariant);

        var cachedEnhanced = await _cache.TryReadAsync(enhancedKey, cancellationToken).ConfigureAwait(false);
        if (cachedEnhanced is not null)
        {
            progress?.Report(1d);
            trace?.Write($"语音增强缓存命中：{cachedEnhanced.Duration}");
            return cachedEnhanced;
        }

        var raw = await LoadRawAsync(rawKey, sourcePath, ffmpegPath, DecodeShare, progress, cancellationToken, trace)
            .ConfigureAwait(false);

        progress?.Report(DecodeShare);
        var enhanced = await Task.Run(
                () => _enhancer.Enhance(raw.Samples, raw.SampleRate, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        var result = new DecodedAudio(enhanced.Samples, enhanced.SampleRate);
        await _cache.WriteAsync(enhancedKey, result, cancellationToken).ConfigureAwait(false);
        progress?.Report(1d);
        return result;
    }

    private async Task<DecodedAudio> LoadRawAsync(NormalizedAudioKey key, string sourcePath, string ffmpegPath,
        double weight, IProgress<double>? progress, CancellationToken cancellationToken, IDebugTrace? trace)
    {
        var cached = await _cache.TryReadAsync(key, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            progress?.Report(weight);
            trace?.Write($"解码缓存命中：{cached.Duration}（{sourcePath}）");
            return cached;
        }

        var decodeProgress = progress is null
            ? null
            : new Progress<double>(value => progress.Report(value * weight));

        var decoded = await FfmpegPcmDecoder
            .DecodeAsync(sourcePath, ffmpegPath, decodeProgress, cancellationToken, trace)
            .ConfigureAwait(false);

        await _cache.WriteAsync(key, decoded, cancellationToken).ConfigureAwait(false);
        progress?.Report(weight);
        return decoded;
    }
}
