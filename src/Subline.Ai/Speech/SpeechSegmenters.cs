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
            MinSilenceDurationMs = 500,
            SpeechPadMs = 150
        });

        return speeches
            .Select(s => new SpeechRange((double)s.Start / sampleRate, (double)s.End / sampleRate))
            .Where(s => s.Duration > 0.1)
            .ToList();
    }

    public void Dispose() => _vad.Dispose();
}

public sealed class SentenceAlignedSegmenter : ISpeechSegmenter
{
    private const double MergeGapSeconds = 0.6;
    private const double MaxSegmentSeconds = 12.0;
    private const double PadSeconds = 0.08;
    private const double FrameSeconds = 0.03;
    private const double CutWindowSeconds = 0.3;
    private const double MinCutLeadSeconds = 0.3;

    private readonly ISpeechSegmenter _inner;

    public SentenceAlignedSegmenter(ISpeechSegmenter inner) => _inner = inner;

    public string Name => _inner.Name;

    public IReadOnlyList<SpeechRange> Segment(float[] samples, int sampleRate)
    {
        var ranges = _inner.Segment(samples, sampleRate);
        if (ranges.Count == 0 || samples.Length == 0 || sampleRate <= 0)
        {
            return ranges;
        }

        var totalSeconds = (double)samples.Length / sampleRate;
        var merged = MergeRanges(ranges);
        var (energies, frameSamples) = BuildFrameEnergies(samples, sampleRate);
        var split = SplitLongRanges(merged, energies, frameSamples, sampleRate, totalSeconds);
        return ApplyPadding(split, totalSeconds);
    }

    private static List<SpeechRange> MergeRanges(IReadOnlyList<SpeechRange> ranges)
    {
        var merged = new List<SpeechRange>(ranges.Count);
        foreach (var range in ranges)
        {
            if (range.Duration <= 0)
            {
                continue;
            }

            if (merged.Count == 0)
            {
                merged.Add(range);
                continue;
            }

            var last = merged[^1];
            if (range.StartSeconds - last.EndSeconds <= MergeGapSeconds)
            {
                merged[^1] = last with { EndSeconds = Math.Max(last.EndSeconds, range.EndSeconds) };
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    private static (double[] Energies, int FrameSamples) BuildFrameEnergies(float[] samples, int sampleRate)
    {
        var frameSamples = Math.Max(1, (int)(FrameSeconds * sampleRate));
        var frameCount = samples.Length / frameSamples;
        var energies = new double[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            var offset = i * frameSamples;
            var sum = 0d;
            for (var j = 0; j < frameSamples; j++)
            {
                var value = samples[offset + j];
                sum += value * value;
            }

            energies[i] = Math.Sqrt(sum / frameSamples);
        }

        return (energies, frameSamples);
    }

    private static List<SpeechRange> SplitLongRanges(List<SpeechRange> ranges, double[] energies, int frameSamples,
        int sampleRate, double totalSeconds)
    {
        if (energies.Length == 0)
        {
            return ranges;
        }

        var result = new List<SpeechRange>(ranges.Count);
        foreach (var range in ranges)
        {
            var cursor = Math.Max(0, range.StartSeconds);
            var end = Math.Min(totalSeconds, range.EndSeconds);
            while (end - cursor > MaxSegmentSeconds)
            {
                var cut = FindQuietestCut(energies, frameSamples, sampleRate,
                    cursor + MaxSegmentSeconds * 0.5, cursor + MaxSegmentSeconds,
                    cursor + MinCutLeadSeconds, end - MinCutLeadSeconds);
                result.Add(new SpeechRange(cursor, cut));
                cursor = cut;
            }

            if (end - cursor > 0.05)
            {
                result.Add(new SpeechRange(cursor, end));
            }
        }

        return result;
    }

    private static double FindQuietestCut(double[] energies, int frameSamples, int sampleRate,
        double lower, double upper, double minCut, double maxCut)
    {
        var windowFrames = Math.Max(1, (int)Math.Round(CutWindowSeconds / FrameSeconds));
        var startFrame = Math.Clamp((int)(lower * sampleRate / frameSamples), 0, energies.Length - 1);
        var endFrame = Math.Clamp((int)(upper * sampleRate / frameSamples), startFrame + 1, energies.Length);
        if (endFrame - startFrame < windowFrames)
        {
            return Math.Clamp(upper, minCut, maxCut);
        }

        var bestFrame = -1;
        var bestEnergy = double.MaxValue;
        for (var i = startFrame; i + windowFrames <= endFrame; i++)
        {
            var sum = 0d;
            for (var j = i; j < i + windowFrames; j++)
            {
                sum += energies[j];
            }

            var average = sum / windowFrames;
            if (average < bestEnergy)
            {
                bestEnergy = average;
                bestFrame = i;
            }
        }

        if (bestFrame < 0)
        {
            return Math.Clamp(upper, minCut, maxCut);
        }

        var cut = (bestFrame + windowFrames / 2.0) * frameSamples / sampleRate;
        return Math.Clamp(cut, minCut, maxCut);
    }

    private static List<SpeechRange> ApplyPadding(List<SpeechRange> ranges, double totalSeconds)
    {
        var padded = new List<SpeechRange>(ranges.Count);
        for (var i = 0; i < ranges.Count; i++)
        {
            var start = Math.Max(0, ranges[i].StartSeconds - PadSeconds);
            var end = Math.Min(totalSeconds, ranges[i].EndSeconds + PadSeconds);

            if (i > 0)
            {
                start = Math.Max(start, (ranges[i - 1].EndSeconds + ranges[i].StartSeconds) / 2);
            }

            if (i < ranges.Count - 1)
            {
                end = Math.Min(end, (ranges[i].EndSeconds + ranges[i + 1].StartSeconds) / 2);
            }

            if (end > start)
            {
                padded.Add(new SpeechRange(start, end));
            }
        }

        return padded;
    }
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
                return (new SentenceAlignedSegmenter(new SileroVadSegmenter()), "silero");
            }
            catch (Exception)
            {
                // 原生 ONNX Runtime 版本不匹配时回退能量分段。
            }
        }

        return (new SentenceAlignedSegmenter(new EnergySegmenter()), "energy");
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