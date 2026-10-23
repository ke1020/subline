using SherpaOnnx;

namespace Subline.Ai.Speech;

public sealed class TransducerEngine : IAsrEngine, IDisposable
{
    private readonly OfflineRecognizer _recognizer;

    public TransducerEngine(string modelDirectory, string? modelType = null, int threads = 2)
    {
        var paths = ResolveModelPaths(modelDirectory);
        if (paths is null)
        {
            throw new FileNotFoundException(
                "未找到 Transducer 模型文件（encoder/decoder/joiner）。", modelDirectory);
        }

        var tokens = Path.Combine(modelDirectory, "tokens.txt");
        if (!File.Exists(tokens))
        {
            throw new FileNotFoundException("未找到词表文件（tokens.txt）。", tokens);
        }

        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Transducer = new OfflineTransducerModelConfig
        {
            Encoder = paths.Value.Encoder,
            Decoder = paths.Value.Decoder,
            Joiner = paths.Value.Joiner
        };
        config.ModelConfig.Tokens = tokens;
        if (!string.IsNullOrWhiteSpace(modelType))
        {
            config.ModelConfig.ModelType = modelType;
        }

        config.ModelConfig.NumThreads = Math.Clamp(threads, 1, 8);
        config.ModelConfig.Provider = "cpu";

        _recognizer = new OfflineRecognizer(config);
    }

    public string Recognize(float[] samples, int sampleRate)
    {
        if (samples.Length == 0)
        {
            return string.Empty;
        }

        using var stream = _recognizer.CreateStream();
        stream.AcceptWaveform(sampleRate, samples);
        _recognizer.Decode(stream);
        return stream.Result.Text?.Trim() ?? string.Empty;
    }

    public static (string Encoder, string Decoder, string Joiner)? ResolveModelPaths(string modelDirectory)
    {
        if (!Directory.Exists(modelDirectory))
        {
            return null;
        }

        var encoder = FindFirst(modelDirectory, "encoder*.onnx");
        var decoder = FindFirst(modelDirectory, "decoder*.onnx");
        var joiner = FindFirst(modelDirectory, "joiner*.onnx");
        if (encoder is null || decoder is null || joiner is null)
        {
            return null;
        }

        return (encoder, decoder, joiner);
    }

    private static string? FindFirst(string directory, string pattern)
        => Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories).FirstOrDefault();

    public void Dispose() => _recognizer.Dispose();
}