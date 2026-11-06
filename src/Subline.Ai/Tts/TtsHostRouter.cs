using Subline.Ai.Engine;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>
/// 把 <see cref="ICrispAsrTtsHost"/> 的调用按模型所属引擎分派给具体宿主。
/// <para>
/// 同一时刻只保留一个引擎的服务进程：切换引擎前会先停掉上一个，
/// 否则两套服务会同时占着显存/端口（模型本身就有 GB 级）。
/// </para>
/// </summary>
public sealed class TtsHostRouter : ICrispAsrTtsHost
{
    private readonly CrispAsrTtsHost _crispAsr;
    private readonly AudioCppTtsHost _audioCpp;
    private readonly object _gate = new();

    private string _activeEngine = EngineSpecs.CrispAsrId;

    public TtsHostRouter(CrispAsrTtsHost crispAsr, AudioCppTtsHost audioCpp)
    {
        _crispAsr = crispAsr;
        _audioCpp = audioCpp;

        _crispAsr.StatusChanged += OnStatusChanged;
        _audioCpp.StatusChanged += OnStatusChanged;
    }

    private ICrispAsrTtsHost Active
    {
        get
        {
            lock (_gate)
            {
                return string.Equals(_activeEngine, EngineSpecs.AudioCppId, StringComparison.OrdinalIgnoreCase)
                    ? _audioCpp
                    : _crispAsr;
            }
        }
    }

    public TtsServiceStatus Status => Active.Status;

    public TtsSession? Session => Active.Session;

    public string? LastCommandLine => Active.LastCommandLine;

    public string? LastEngineOutput => Active.LastEngineOutput;

    public event EventHandler? StatusChanged;

    public async Task<TtsSession> EnsureAsync(string executablePath, TtsModelInfo model, string voicePath,
        string? referenceText, bool useGpu, IDebugTrace? trace, CancellationToken cancellationToken,
        string? ffmpegPath = null, string? language = null)
    {
        var engine = EngineSpecs.Resolve(model.Engine).Id;

        // 换引擎先停掉旧的常驻服务，避免同时加载两套模型。
        ICrispAsrTtsHost previous;
        lock (_gate)
        {
            previous = string.Equals(_activeEngine, engine, StringComparison.OrdinalIgnoreCase)
                ? null!
                : string.Equals(_activeEngine, EngineSpecs.AudioCppId, StringComparison.OrdinalIgnoreCase)
                    ? _audioCpp
                    : _crispAsr;
            _activeEngine = engine;
        }

        if (previous is not null && previous.Status.IsRunning)
        {
            try
            {
                await previous.StopAsync(trace).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // 旧服务停止失败不阻塞新服务启动。
            }
        }

        var host = Active;
        var session = await host
            .EnsureAsync(executablePath, model, voicePath, referenceText, useGpu, trace, cancellationToken,
                ffmpegPath, language)
            .ConfigureAwait(false);

        StatusChanged?.Invoke(this, EventArgs.Empty);
        return session;
    }

    public Task SynthesizeAsync(TtsSession session, string text, string outputPath, IDebugTrace? trace,
        CancellationToken cancellationToken)
        => string.Equals(session.Engine, EngineSpecs.AudioCppId, StringComparison.OrdinalIgnoreCase)
            ? _audioCpp.SynthesizeAsync(session, text, outputPath, trace, cancellationToken)
            : _crispAsr.SynthesizeAsync(session, text, outputPath, trace, cancellationToken);

    public async Task StopAsync(IDebugTrace? trace)
    {
        await _audioCpp.StopAsync(trace).ConfigureAwait(false);
        await _crispAsr.StopAsync(trace).ConfigureAwait(false);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<TtsBackends> GetBackendsAsync(TtsSession session, CancellationToken cancellationToken)
        => string.Equals(session.Engine, EngineSpecs.AudioCppId, StringComparison.OrdinalIgnoreCase)
            ? await _audioCpp.GetBackendsAsync(session, cancellationToken).ConfigureAwait(false)
            : await _crispAsr.GetBackendsAsync(session, cancellationToken).ConfigureAwait(false);

    public void Dispose()
    {
        _crispAsr.StatusChanged -= OnStatusChanged;
        _audioCpp.StatusChanged -= OnStatusChanged;
        _audioCpp.Dispose();
        _crispAsr.Dispose();
    }

    private void OnStatusChanged(object? sender, EventArgs e) => StatusChanged?.Invoke(this, EventArgs.Empty);
}
