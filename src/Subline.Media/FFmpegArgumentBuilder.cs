namespace Subline.Media;

public enum FfmpegPlanKind
{
    Remux,
    ExtractAudio,
    BurnInSubtitles
}

public sealed record FfmpegPlan(
    FfmpegPlanKind Kind,
    string InputPath,
    string OutputPath,
    string? SubtitlePath = null,
    string AudioFormat = "wav",
    int SampleRate = 16000,
    int Channels = 1);

public static class FfmpegArgumentBuilder
{
    private static readonly string[] CommonPrefix = { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };

    public static IReadOnlyList<string> Build(FfmpegPlan plan)
    {
        var args = new List<string>(CommonPrefix);
        args.Add("-i");
        args.Add(plan.InputPath);

        switch (plan.Kind)
        {
            case FfmpegPlanKind.Remux:
                args.Add("-c");
                args.Add("copy");
                break;

            case FfmpegPlanKind.ExtractAudio:
                args.Add("-vn");
                args.Add("-ac");
                args.Add(plan.Channels.ToString());
                args.Add("-ar");
                args.Add(plan.SampleRate.ToString());
                args.Add("-c:a");
                args.Add(AudioCodec(plan.AudioFormat));
                break;

            case FfmpegPlanKind.BurnInSubtitles:
                args.Add("-vf");
                args.Add($"subtitles={EscapeFilterPath(plan.SubtitlePath ?? throw new ArgumentException("烧录字幕需要字幕文件路径", nameof(plan)))}");
                args.Add("-c:v");
                args.Add("libx264");
                args.Add("-crf");
                args.Add("23");
                args.Add("-c:a");
                args.Add("copy");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(plan), plan.Kind, "未支持的处理方式");
        }

        args.Add(plan.OutputPath);
        return args;
    }

    public static IReadOnlyList<string> BuildProbe(string inputPath) => new[]
    {
        "-hide_banner", "-v", "error", "-print_format", "json", "-show_format", "-show_streams", inputPath
    };

    public static string EscapeFilterPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        normalized = normalized.Replace(":", "\\:");
        normalized = normalized.Replace("'", "\\'");
        normalized = normalized.Replace("[", "\\[");
        normalized = normalized.Replace("]", "\\]");
        return $"'{normalized}'";
    }

    private static string AudioCodec(string format) => format.ToLowerInvariant() switch
    {
        "wav" => "pcm_s16le",
        "flac" => "flac",
        "mp3" => "libmp3lame",
        "aac" => "aac",
        _ => "pcm_s16le"
    };
}