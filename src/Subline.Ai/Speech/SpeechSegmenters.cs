namespace Subline.Ai.Speech;

public readonly record struct SpeechRange(double StartSeconds, double EndSeconds)
{
    public double Duration => EndSeconds - StartSeconds;
}

public interface ISpeechSegmenter
{
    string Name { get; }

    IReadOnlyList<SpeechRange> Segment(float[] samples, int sampleRate);
}

public sealed class WholeAudioSegmenter : ISpeechSegmenter
{
    public string Name => "off";

    public IReadOnlyList<SpeechRange> Segment(float[] samples, int sampleRate)
    {
        if (samples.Length == 0)
        {
            return Array.Empty<SpeechRange>();
        }

        return new[] { new SpeechRange(0, (double)samples.Length / sampleRate) };
    }
}

public sealed class EnergySegmenter : ISpeechSegmenter
{
    private const double FrameSeconds = 0.03;
    private const double GapSeconds = 0.35;
    private const double MinSpeechSeconds = 0.18;

    public string Name => "energy";

    public IReadOnlyList<SpeechRange> Segment(float[] samples, int sampleRate)
    {
        if (samples.Length == 0)
        {
            return Array.Empty<SpeechRange>();
        }

        var frame = Math.Max(1, (int)(FrameSeconds * sampleRate));
        var frameCount = samples.Length / frame;
        if (frameCount == 0)
        {
            return new[] { new SpeechRange(0, (double)samples.Length / sampleRate) };
        }

        var energies = new double[frameCount];
        var peak = 0d;
        for (var i = 0; i < frameCount; i++)
        {
            var offset = i * frame;
            var sum = 0d;
            for (var j = 0; j < frame; j++)
            {
                var value = samples[offset + j];
                sum += value * value;
            }

            energies[i] = Math.Sqrt(sum / frame);
            peak = Math.Max(peak, energies[i]);
        }

        if (peak < 1e-4)
        {
            return Array.Empty<SpeechRange>();
        }

        var threshold = Math.Max(0.006, peak * 0.12);
        var maxGapFrames = Math.Max(1, (int)(GapSeconds / FrameSeconds));
        var minSpeechFrames = Math.Max(1, (int)(MinSpeechSeconds / FrameSeconds));

        var ranges = new List<SpeechRange>();
        var index = 0;
        while (index < frameCount)
        {
            while (index < frameCount && energies[index] < threshold)
            {
                index++;
            }

            if (index >= frameCount)
            {
                break;
            }

            var start = index;
            var lastLoud = index;
            while (index < frameCount)
            {
                if (energies[index] >= threshold)
                {
                    lastLoud = index;
                }
                else if (index - lastLoud > maxGapFrames)
                {
                    break;
                }

                index++;
            }

            var end = Math.Min(frameCount - 1, lastLoud);
            if (end - start + 1 < minSpeechFrames)
            {
                continue;
            }

            var startSeconds = (double)start * frame / sampleRate;
            var endSeconds = Math.Min((double)(end + 1) * frame / sampleRate, (double)samples.Length / sampleRate);
            if (ranges.Count > 0 && startSeconds - ranges[^1].EndSeconds < GapSeconds)
            {
                ranges[^1] = ranges[^1] with { EndSeconds = endSeconds };
            }
            else
            {
                ranges.Add(new SpeechRange(startSeconds, endSeconds));
            }
        }

        return ranges;
    }
}

public sealed class SileroVadSegmenter : ISpeechSegmenter, IDisposable
{
    private readonly SileroVad.Vad _vad = new();

    public string Name => "silero";

    public IReadOnlyList<SpeechRange> Segment(float[] samples, int sampleRate)
    {
        if (samples.Length == 0)
        {
            return Array.Empty<SpeechRange>();
        }

        var speeches = _vad.GetSpeechTimestamps(samples, new SileroVad.VadOptions
        {
            SampleRate = sampleRate,
            Threshold = 0.5f,
            MinSpeechDurationMs = 180,
            MinSilenceDurationMs = 320,
            SpeechPadMs = 120
        });

        return speeches
            .Select(s => new SpeechRange((double)s.Start / sampleRate, (double)s.End / sampleRate))
            .Where(s => s.Duration > 0.1)
            .ToList();
    }

    public void Dispose() => _vad.Dispose();
}

public static class SpeechSegmenterFactory
{
    private static readonly Lazy<bool> SileroAvailable = new(ProbeSilero);

    public static (ISpeechSegmenter Segmenter, string Mode) Create(bool useVad)
    {
        if (!useVad)
        {
            return (new WholeAudioSegmenter(), "off");
        }

        if (SileroAvailable.Value)
        {
            try
            {
                return (new SileroVadSegmenter(), "silero");
            }
            catch (Exception)
            {
                // 原生 ONNX Runtime 版本不匹配时回退能量分段。
            }
        }

        return (new EnergySegmenter(), "energy");
    }

    private static bool ProbeSilero()
    {
        try
        {
            using var vad = new SileroVad.Vad();
            var probe = new float[16000];
            _ = vad.GetSpeechTimestamps(probe, new SileroVad.VadOptions { SampleRate = 16000 });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}