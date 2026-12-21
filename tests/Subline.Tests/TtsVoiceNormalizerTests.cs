using System.Diagnostics;
using Subline.Ai.Tts;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 参考音色格式兼容：引擎只接受 WAV，mp3 等非 WAV 格式必须在启动服务前自动转换，
/// 避免把无法加载的文件直接交给引擎而在启动或合成阶段报错。
/// </summary>
public sealed class TtsVoiceNormalizerTests
{
    [Fact]
    public async Task 音色包原样返回且不依赖进行转换()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.WriteFile("voice.gguf", "pack");

        var result = await TtsVoiceNormalizer.EnsureCompatibleAsync(
            path, "qwen3-tts-0.6b-base", ffmpegPath: null, trace: null, CancellationToken.None);

        Assert.Equal(path, result);
    }

    [Fact]
    public async Task 符合要求的WAV无需转换原样返回()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Combine("voice.wav");
        WavFile.WriteSilence(path, TimeSpan.FromSeconds(0.1), 24000, 1, 16);

        var qwen = await TtsVoiceNormalizer.EnsureCompatibleAsync(
            path, "qwen3-tts-0.6b-base", ffmpegPath: null, trace: null, CancellationToken.None);
        var index = await TtsVoiceNormalizer.EnsureCompatibleAsync(
            path, "indextts", ffmpegPath: null, trace: null, CancellationToken.None);

        Assert.Equal(path, qwen);
        Assert.Equal(path, index);
    }

    [Fact]
    public async Task 非WAV参考音频缺少ffmpeg时给出可操作提示()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.WriteFile("voice.mp3", "not-a-real-mp3");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TtsVoiceNormalizer.EnsureCompatibleAsync(
                path, "indextts", ffmpegPath: null, trace: null, CancellationToken.None));

        Assert.Contains(".mp3", error.Message, StringComparison.Ordinal);
        Assert.Contains("WAV", error.Message, StringComparison.Ordinal);
        Assert.Contains("ffmpeg", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 不满足采样率要求的WAV缺少ffmpeg时给出可操作提示()
    {
        using var workspace = new TestWorkspace();
        var path = workspace.Combine("voice.wav");
        WavFile.WriteSilence(path, TimeSpan.FromSeconds(0.1), 16000, 1, 16);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TtsVoiceNormalizer.EnsureCompatibleAsync(
                path, "qwen3-tts-0.6b-base", ffmpegPath: null, trace: null, CancellationToken.None));

        Assert.Contains("24000 Hz", error.Message, StringComparison.Ordinal);
        Assert.Contains("ffmpeg", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task mp3参考音频自动转换为目标WAV()
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        var sourceWav = workspace.Combine("voice.wav");
        WavFile.WriteSilence(sourceWav, TimeSpan.FromSeconds(0.2), 16000, 1, 16);
        var mp3 = workspace.Combine("voice.mp3");

        var encoded = await RunAsync(ffmpeg,
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-i", sourceWav, "-c:a", "libmp3lame", "-q:a", "2", mp3);
        if (encoded != 0 || !File.Exists(mp3))
        {
            // 本机 ffmpeg 缺少 mp3 编码器时跳过，避免把环境差异算成产品缺陷。
            return;
        }

        string? converted = null;
        string? converted24k = null;
        try
        {
            converted = await TtsVoiceNormalizer.EnsureCompatibleAsync(
                mp3, "indextts", ffmpeg, trace: null, CancellationToken.None);

            Assert.NotEqual(mp3, converted);
            Assert.EndsWith(".wav", converted, StringComparison.OrdinalIgnoreCase);
            var preserveRate = WavFile.Read(converted);
            Assert.Equal(16000, preserveRate.SampleRate);
            Assert.Equal(1, preserveRate.Channels);
            Assert.Equal(16, preserveRate.BitsPerSample);

            converted24k = await TtsVoiceNormalizer.EnsureCompatibleAsync(
                mp3, "qwen3-tts-0.6b-base", ffmpeg, trace: null, CancellationToken.None);

            var required24k = WavFile.Read(converted24k);
            Assert.Equal(TtsVoiceNormalizer.RequiredSampleRate, required24k.SampleRate);
            Assert.Equal(1, required24k.Channels);
            Assert.Equal(16, required24k.BitsPerSample);
        }
        finally
        {
            TryDelete(converted);
            TryDelete(converted24k);
        }
    }

    private static string? FindFfmpeg()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "ffmpeg.exe", "ffmpeg" } : new[] { "ffmpeg" };
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return null;
    }

    private static async Task<int> RunAsync(string executable, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return -1;
        }

        var errorTask = process.StandardError.ReadToEndAsync();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(errorTask, outputTask).ConfigureAwait(false);
        return process.ExitCode;
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
