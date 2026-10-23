using SherpaOnnx;

namespace Subline.Ai.Speech;

public sealed class SenseVoiceEngine : IAsrEngine, IDisposable
{
    private readonly OfflineRecognizer _recognizer;

    public SenseVoiceEngine(string modelDirectory, string language, int threads = 2)
    {
        var model = ResolveModelPath(modelDirectory);
        if (model is null)
        {
            throw new FileNotFoundException("未找到 SenseVoice 模型文件（model.int8.onnx）。", modelDirectory);
        }

        var tokens = Path.Combine(modelDirectory, "tokens.txt");
        if (!File.Exists(tokens))
        {
            throw new FileNotFoundException("未找到 SenseVoice 词表文件（tokens.txt）。", tokens);
        }

        var config = new OfflineRecognizerConfig();
        config.ModelConfig.SenseVoice = new OfflineSenseVoiceModelConfig
        {
            Model = model,
            Language = language,
            UseInverseTextNormalization = 1
        };
        config.ModelConfig.Tokens = tokens;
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

    public static string? ResolveModelPath(string modelDirectory)
    {
        foreach (var name in new[] { "model.int8.onnx", "model.onnx" })
        {
            var path = Path.Combine(modelDirectory, name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    public void Dispose() => _recognizer.Dispose();
}