using Subline.Ai.Tts;
using Subline.Core.Diagnostics;

namespace Subline.Tests;

/// <summary>
/// 可控的 <see cref="ICrispAsrTtsHost"/>：不启动真实进程，按需「正常出音」「卡住等取消」「中途报错」，
/// 用来在无引擎环境下跑通 <see cref="TtsSynthesisService"/> 的中断与清理路径。
/// </summary>
internal sealed class FakeTtsHost : ICrispAsrTtsHost
{
    private readonly TtsServiceStatus _status;
    private TtsSession? _session;

    public FakeTtsHost(TtsModelInfo model, string voicePath, TimeSpan? clipLength = null, bool running = true)
    {
        ClipLength = clipLength ?? TimeSpan.FromSeconds(1);
        _status = new TtsServiceStatus(
            IsRunning: running,
            BaseUrl: running ? "http://127.0.0.1:1" : null,
            ModelDisplayName: model.DisplayName,
            ModelFileName: Path.GetFileName(model.ModelPath),
            ModelPath: model.ModelPath,
            VoicePath: voicePath,
            ReferenceText: null,
            StartedAt: DateTimeOffset.Now,
            UseGpu: false,
            Crashed: !running,
            ExitCode: running ? null : 1);
        _session = running ? new TtsSession("http://127.0.0.1:1", "fake-session") : null;
    }

    /// <summary>每句写入的音频长度；零振幅会被服务的静音裁剪逻辑原样保留。</summary>
    public TimeSpan ClipLength { get; }

    /// <summary>已收到的合成请求数（从 0 开始计）。</summary>
    public int Calls { get; private set; }

    /// <summary>第 n 次调用开始时完成（n 从 1 开始），便于用例在「第二句刚发出」时取消。</summary>
    public TaskCompletionSource<int> CallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>按调用序号（0-based）注入行为：卡住、抛异常等。</summary>
    public Func<int, CancellationToken, Task>? Intercept { get; set; }

    /// <summary>已成功落盘的片段路径，用来验证临时片段确实被写到了 <c>.tts</c> 下。</summary>
    public List<string> Written { get; } = [];

    public TtsServiceStatus Status => _status;

    public TtsSession? Session => _session;

    public string? LastCommandLine => "fake-crispasr --model fake.gguf";

    public string? LastEngineOutput => null;

    public event EventHandler? StatusChanged
    {
        add { }
        remove { }
    }

    public Task<TtsSession> EnsureAsync(string executablePath, TtsModelInfo model, string voicePath,
        string? referenceText, bool useGpu, IDebugTrace? trace, CancellationToken cancellationToken,
        string? ffmpegPath = null, string? language = null)
    {
        _session ??= new TtsSession("http://127.0.0.1:1", "fake-session");
        return Task.FromResult(_session);
    }

    public async Task SynthesizeAsync(TtsSession session, string text, string outputPath, IDebugTrace? trace,
        CancellationToken cancellationToken)
    {
        var index = Calls++;
        CallStarted.TrySetResult(Calls);

        if (Intercept is not null)
        {
            await Intercept(index, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();

        WavFile.WriteSilence(outputPath, ClipLength);
        Written.Add(outputPath);
    }

    public Task<TtsBackends> GetBackendsAsync(TtsSession session, CancellationToken cancellationToken)
        => Task.FromResult(TtsBackends.Empty);

    public Task StopAsync(IDebugTrace? trace)
    {
        _session = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _session = null;
}
