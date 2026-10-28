using System.Runtime.InteropServices;
using Avalonia.Threading;
using NAudio;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Subline.Media;

namespace Subline.Services;

/// <summary>编辑器用的轻量音频播放（NAudio / WASAPI）：只负责播放、定位与位置回读。</summary>
public interface IAudioPlayback : IDisposable
{
    /// <summary>是否已成功载入可播放的音频。</summary>
    bool IsLoaded { get; }

    bool IsPlaying { get; }

    TimeSpan Duration { get; }

    TimeSpan Position { get; }

    event EventHandler<TimeSpan>? PositionChanged;

    event EventHandler? PlaybackEnded;

    /// <summary>载入媒体文件（视频会先提取音轨）；失败返回 <c>false</c>，调用方应降级为静音预览。</summary>
    Task<bool> LoadAsync(string mediaPath, CancellationToken cancellationToken = default);

    void Play();

    void Pause();

    void Seek(TimeSpan position);
}

public interface IAudioPlaybackFactory
{
    /// <summary>
    /// 当前平台是否有可用的音频输出后端。NAudio 只能走 WASAPI，也就只有 Windows 能用；
    /// 其它平台必须如实返回 false，让界面禁用播放并说明原因，而不是点一下就崩或静默无声。
    /// </summary>
    bool IsSupported { get; }

    IAudioPlayback Create();
}

public sealed class AudioPlaybackFactory : IAudioPlaybackFactory
{
    private readonly IAudioTrackExtractor _extractor;

    public AudioPlaybackFactory(IAudioTrackExtractor extractor)
    {
        _extractor = extractor;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public IAudioPlayback Create() => new NaudioAudioPlayback(_extractor);
}

public sealed class NaudioAudioPlayback : IAudioPlayback
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>WASAPI 输出缓冲带来的听觉延迟，回读位置时扣除，避免播放头领先于声音。</summary>
    private static readonly TimeSpan OutputLatency = TimeSpan.FromMilliseconds(30);

    private readonly IAudioTrackExtractor _extractor;
    private readonly DispatcherTimer _timer;

    private AudioFileReader? _reader;
    private WasapiOut? _output;
    private bool _disposed;

    /// <summary>
    /// 主动 Stop 的次数。WasapiOut 的 PlaybackStopped 可能经 SynchronizationContext 延后到 UI 线程送达，
    /// 用一个瞬时标志会在事件到达时已经复位，导致把「seek 引起的停止」误判成播放结束。
    /// </summary>
    private int _expectedStops;

    public NaudioAudioPlayback(IAudioTrackExtractor extractor)
    {
        _extractor = extractor;
        _timer = new DispatcherTimer(PollInterval, DispatcherPriority.Background, (_, _) => RaisePositionChanged());
        _timer.Stop();
    }

    public bool IsLoaded => _reader is not null;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;

    public TimeSpan Position => _reader is null ? TimeSpan.Zero : Clamp(_reader.CurrentTime - OutputLatency);

    public event EventHandler<TimeSpan>? PositionChanged;

    public event EventHandler? PlaybackEnded;

    public async Task<bool> LoadAsync(string mediaPath, CancellationToken cancellationToken = default)
    {
        Release();

        // 非 Windows 上没有 WASAPI，直接判定不可播放：既省掉一次 ffmpeg 转码，也不会在 WasapiOut 上炸掉。
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var playable = await _extractor.EnsurePlayableAsync(mediaPath, cancellationToken).ConfigureAwait(true);
        if (playable is null)
        {
            return false;
        }

        try
        {
            var reader = new AudioFileReader(playable);
            var output = new WasapiOut(AudioClientShareMode.Shared, 60);
            output.Init(reader);
            output.PlaybackStopped += OnPlaybackStopped;

            _reader = reader;
            _output = output;
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                                       or UnauthorizedAccessException or MmException or COMException
                                       or ArgumentException)
        {
            Release();
            return false;
        }
    }

    public void Play()
    {
        if (_output is null || _disposed)
        {
            return;
        }

        _output.Play();
        _timer.Start();
    }

    public void Pause()
    {
        _output?.Pause();
        _timer.Stop();
        RaisePositionChanged();
    }

    public void Seek(TimeSpan position)
    {
        if (_reader is null || _output is null)
        {
            return;
        }

        var wasPlaying = _output.PlaybackState == PlaybackState.Playing;

        // 停一次输出以清空缓冲：否则恢复播放时会先播出 seek 之前的旧数据，
        // 表现为「跳到此处后声音比播放头晚一截」。
        if (_output.PlaybackState != PlaybackState.Stopped)
        {
            _expectedStops++;
            try
            {
                _output.Stop();
            }
            catch (Exception ex) when (ex is MmException or COMException or InvalidOperationException
                                           or ObjectDisposedException)
            {
                // 输出已被设备移除/释放：这次停止不会再有 PlaybackStopped，撤销计数。
                _expectedStops--;
            }
        }

        _reader.CurrentTime = Clamp(position);

        if (wasPlaying)
        {
            _output.Play();
            _timer.Start();
        }

        RaisePositionChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        Release();
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        // 主动 Stop（seek）不是播放结束。
        if (_expectedStops > 0)
        {
            _expectedStops--;
            return;
        }

        _timer.Stop();
        RaisePositionChanged();

        if (e.Exception is not null)
        {
            return;
        }

        // 回调在声卡线程，事件统一回 UI 线程。
        Dispatcher.UIThread.Post(() => PlaybackEnded?.Invoke(this, EventArgs.Empty));
    }

    private void RaisePositionChanged()
    {
        if (_reader is null || _disposed)
        {
            return;
        }

        PositionChanged?.Invoke(this, Position);
    }

    private TimeSpan Clamp(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return _reader is not null && value > _reader.TotalTime ? _reader.TotalTime : value;
    }

    private void Release()
    {
        if (_output is not null)
        {
            _output.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                _output.Stop();
            }
            catch (Exception ex) when (ex is MmException or COMException or InvalidOperationException
                                           or ObjectDisposedException)
            {
                // 设备已被移除或输出已释放，忽略。
            }

            _output.Dispose();
            _output = null;
        }

        _reader?.Dispose();
        _reader = null;
    }
}
