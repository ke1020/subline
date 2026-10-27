using SherpaOnnx;

namespace Subline.Ai.Speech;

public sealed record EnhancedAudio(float[] Samples, int SampleRate);

public sealed class SpeechEnhancer : IDisposable
{
    public const string ModelFileName = "gtcrn_simple.onnx";

    private readonly object _gate = new();
    private OfflineSpeechDenoiser? _denoiser;
    private bool _disposed;

    public string? ModelPath => ResolveModelPath();

    public bool ModelFileExists => ModelPath is not null;

    /// <summary>
    /// 增强结果的缓存标识：模型文件路径 + 大小 + 修改时间，模型更新后旧缓存自动失效。
    /// </summary>
    public string CacheVariant
    {
        get
        {
            var path = ModelPath;
            if (path is null)
            {
                return "enhance:missing";
            }

            var info = new FileInfo(path);
            return $"enhance:{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
    }

    public EnhancedAudio Enhance(float[] samples, int sampleRate, CancellationToken cancellationToken)
    {
        var path = ModelPath ?? throw new FileNotFoundException(
            $"未找到语音增强模型 {ModelFileName}，请确认 res 目录中包含该文件。");

        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            var denoiser = _denoiser ??= CreateDenoiser(path);
            var output = denoiser.Run(samples, sampleRate);
            try
            {
                if (output.NumSamples == 0)
                {
                    throw new InvalidOperationException("语音增强未返回音频数据。");
                }

                return new EnhancedAudio(output.Samples, output.SampleRate);
            }
            finally
            {
                output.Dispose();
            }
        }
    }

    private static OfflineSpeechDenoiser CreateDenoiser(string modelPath)
    {
        var config = new OfflineSpeechDenoiserConfig
        {
            Model = new OfflineSpeechDenoiserModelConfig
            {
                Gtcrn = new OfflineSpeechDenoiserGtcrnModelConfig { Model = modelPath },
                NumThreads = 2,
                Provider = "cpu",
                Debug = 0
            }
        };

        return new OfflineSpeechDenoiser(config);
    }

    private static string? ResolveModelPath()
    {
        foreach (var directory in CandidateDirectories())
        {
            var path = Path.Combine(directory, ModelFileName);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "res");
        yield return Path.Combine(AppContext.BaseDirectory, ".res");
        yield return Path.Combine(Environment.CurrentDirectory, ".res");
        yield return Environment.CurrentDirectory;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _denoiser?.Dispose();
            _denoiser = null;
        }
    }
}
