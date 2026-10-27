using SherpaOnnx;
using Subline.Ai.Models;

namespace Subline.Ai.Speech;

public sealed record EnhancedAudio(float[] Samples, int SampleRate);

public sealed class SpeechEnhancer : IDisposable
{
    /// <summary>清单里的 GTCRN 增强模型 id，落盘 <c>models/enhance/gtcrn-simple/</c>。</summary>
    public const string ModelId = "gtcrn-simple";

    public const string ModelFileName = "gtcrn_simple.onnx";

    private readonly IModelInstaller _installer;
    private readonly object _gate = new();
    private OfflineSpeechDenoiser? _denoiser;
    private bool _disposed;

    public SpeechEnhancer(IModelInstaller installer)
    {
        _installer = installer;
    }

    public string? ModelPath => ResolveModelPath();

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
            $"未安装语音增强模型 {ModelFileName}，请在「模型」中下载 GTCRN 后再启用语音增强。");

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

    /// <summary>增强模型和其它模型一样只从模型清单的安装目录解析。</summary>
    private string? ResolveModelPath()
    {
        var descriptor = ModelCatalog.Find(ModelId);
        if (descriptor is null || !_installer.IsInstalled(descriptor))
        {
            return null;
        }

        var path = Path.Combine(_installer.GetModelPath(descriptor), ModelFileName);
        return File.Exists(path) ? path : null;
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
