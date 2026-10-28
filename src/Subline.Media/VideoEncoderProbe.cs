using Subline.Core;

namespace Subline.Media;

/// <summary>本机硬件编码能力：界面按它决定显示哪些编码选项，任务执行前也按它做校验。</summary>
public interface IVideoEncoderProbe
{
    /// <summary>
    /// 探测本机真正可用的硬件编码器（不含软件编码）。结果会缓存，<see cref="Reset"/> 后重新探测。
    /// 探测失败一律按「不可用」处理：宁可不给选项，也不能让用户选了一个跑不起来的编码器。
    /// </summary>
    Task<IReadOnlySet<VideoEncoderKind>> GetSupportedAsync(CancellationToken cancellationToken = default);

    /// <summary>最近一次探测中不可用的编码器及原因，用于日志排查。</summary>
    IReadOnlyDictionary<VideoEncoderKind, string> Failures { get; }

    void Reset();
}

/// <summary>
/// 「ffmpeg 里编译了」不等于「这台机器能用」：NVENC 在没装显卡驱动的机器上会报
/// <c>Cannot load nvcuda.dll</c>，QSV / AMF / VAAPI / VideoToolbox 也各有各的前置条件。
/// 因此这里先按 <c>ffmpeg -encoders</c> 过滤候选，再真正编 3 帧验证一次。
/// </summary>
public sealed class FfmpegVideoEncoderProbe : IVideoEncoderProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);
    private const int ProbeConcurrency = 2;

    private readonly IFFmpegLocator _locator;
    private readonly IFFmpegRunner _runner;
    private readonly IFFmpegEncoderCatalog _catalog;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<VideoEncoderKind, string> _failures = new();

    private IReadOnlySet<VideoEncoderKind>? _cached;

    public FfmpegVideoEncoderProbe(IFFmpegLocator locator, IFFmpegRunner runner, IFFmpegEncoderCatalog catalog)
    {
        _locator = locator;
        _runner = runner;
        _catalog = catalog;
    }

    public IReadOnlyDictionary<VideoEncoderKind, string> Failures => _failures;

    public void Reset()
    {
        _cached = null;
        _failures.Clear();
    }

    public async Task<IReadOnlySet<VideoEncoderKind>> GetSupportedAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is { } done)
        {
            return done;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cached is { } cached)
            {
                return cached;
            }

            var toolchain = await _locator.ResolveAsync(cancellationToken).ConfigureAwait(false);
            if (toolchain is null)
            {
                _cached = new HashSet<VideoEncoderKind>();
                return _cached;
            }

            var available = await _catalog.GetAsync(cancellationToken).ConfigureAwait(false);
            var candidates = VideoEncoders.PlatformCandidates()
                .Where(kind => available.Contains(VideoEncoders.HardwareName(kind)!))
                .ToArray();

            if (candidates.Length == 0)
            {
                _cached = new HashSet<VideoEncoderKind>();
                return _cached;
            }

            var supported = new HashSet<VideoEncoderKind>();
            using var throttler = new SemaphoreSlim(ProbeConcurrency);
            var tasks = candidates.Select(async kind =>
            {
                await throttler.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var failure = await ProbeOneAsync(toolchain.FfmpegPath, kind, cancellationToken)
                        .ConfigureAwait(false);

                    lock (_failures)
                    {
                        if (failure is null)
                        {
                            supported.Add(kind);
                        }
                        else
                        {
                            _failures[kind] = failure;
                        }
                    }
                }
                finally
                {
                    throttler.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
            _cached = supported;
            return supported;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>试编码，成功返回 <c>null</c>，失败返回原因摘要。</summary>
    private async Task<string?> ProbeOneAsync(string ffmpegPath, VideoEncoderKind kind,
        CancellationToken cancellationToken)
    {
        if (VideoEncoders.HardwareName(kind) is not { } name)
        {
            return "not a hardware encoder";
        }

        var vaapiDevice = kind is VideoEncoderKind.H264Vaapi or VideoEncoderKind.HevcVaapi
            ? FindVaapiDevice()
            : null;

        if (kind is VideoEncoderKind.H264Vaapi or VideoEncoderKind.HevcVaapi && vaapiDevice is null)
        {
            return "找不到 /dev/dri/renderD* 渲染节点";
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        FFmpegRunResult result;
        try
        {
            result = await _runner.RunAsync(
                new FFmpegRequest(ffmpegPath, BuildArguments(name, vaapiDevice)),
                progress: null, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return "探测超时";
        }

        if (result.Succeeded)
        {
            return null;
        }

        var tail = result.ErrorTail.Trim();
        if (tail.Length > 300)
        {
            tail = tail[^300..];
        }

        return result.Canceled ? "探测超时" : string.IsNullOrEmpty(tail) ? $"exit={result.ExitCode}" : tail;
    }

    private static IReadOnlyList<string> BuildArguments(string encoderName, string? vaapiDevice)
    {
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error"
        };

        if (vaapiDevice is not null)
        {
            arguments.Add("-vaapi_device");
            arguments.Add(vaapiDevice);
        }

        arguments.AddRange(new[]
        {
            "-f", "lavfi", "-i", "color=c=black:s=320x240:r=25:d=0.2"
        });

        if (vaapiDevice is not null)
        {
            // VAAPI 编码器只吃显存里的帧，必须先把软帧上传。
            arguments.AddRange(new[] { "-vf", "format=nv12,hwupload" });
        }

        arguments.AddRange(new[]
        {
            "-frames:v", "3", "-c:v", encoderName, "-f", "null", "-"
        });

        return arguments;
    }

    private static string? FindVaapiDevice() => VaapiDevices.Find();
}

/// <summary>Linux 上 VAAPI 编码需要的渲染节点：探测与实际构建参数都得拿同一个。</summary>
public static class VaapiDevices
{
    private const string Preferred = "/dev/dri/renderD128";

    public static string? Find()
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            if (File.Exists(Preferred))
            {
                return Preferred;
            }

            return Directory.EnumerateFiles("/dev/dri", "renderD*")
                .OrderBy(path => path, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
