using Subline.Core;

namespace Subline.Media;

public interface IMediaJobPlanner
{
    MediaJobPlan? CreatePlan(BatchFileType type, string sourcePath, ParameterSet group, FileOverrides? overrides,
        IReadOnlyList<string>? sectionOrder = null, string? outputRoot = null,
        SubtitleStyle? subtitleStyle = null);
}

public sealed class MediaJobPlanner : IMediaJobPlanner
{
    private static readonly string[] VideoOrder =
    {
        MediaParameterValues.OpExtractAudio,
        MediaParameterValues.OpTranscode,
        MediaParameterValues.OpExtractSegments
    };

    private static readonly string[] AudioOrder =
    {
        MediaParameterValues.OpTranscode,
        MediaParameterValues.OpExtractSegments
    };

    public MediaJobPlan? CreatePlan(BatchFileType type, string sourcePath, ParameterSet group, FileOverrides? overrides,
        IReadOnlyList<string>? sectionOrder = null, string? outputRoot = null,
        SubtitleStyle? subtitleStyle = null)
    {
        if (type == BatchFileType.Subtitle || string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(sourcePath);
        var outputDirectory = ResolveOutputDirectory(fullPath, outputRoot);
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var sourceExtension = Path.GetExtension(fullPath).TrimStart('.');

        var order = sectionOrder is { Count: > 0 }
            ? sectionOrder
            : type == BatchFileType.Video ? VideoOrder : AudioOrder;

        var steps = new List<MediaJobStep>();
        if (type == BatchFileType.Video)
        {
            AppendVideoSteps(steps, order, group, overrides, outputDirectory, stem, sourceExtension,
                fullPath, subtitleStyle);
        }
        else
        {
            AppendAudioSteps(steps, order, group, overrides, outputDirectory, stem, sourceExtension);
        }

        return steps.Count == 0 ? null : new MediaJobPlan(fullPath, outputDirectory, steps);
    }

    /// <summary>
    /// 内嵌 / 烧录所需的外挂字幕：显式指定的路径优先，留空时按「同目录 + 同名」探测常见字幕扩展名。
    /// 返回 <c>null</c> 表示没有可用的字幕文件。
    /// </summary>
    public static string? ResolveSubtitlePath(string mediaPath, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var full = Path.GetFullPath(explicitPath.Trim());
            return File.Exists(full) ? full : null;
        }

        var fullMedia = Path.GetFullPath(mediaPath);
        var directory = Path.GetDirectoryName(fullMedia);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var stem = Path.GetFileNameWithoutExtension(fullMedia);
        string[] extensions = [".ass", ".srt", ".ssa", ".vtt"];
        foreach (var extension in extensions)
        {
            var candidate = Path.Combine(directory, stem + extension);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// 解析源文件的输出目录：全局输出目录（默认应用根目录下的 <c>output</c>）下的任务子目录。
    /// </summary>
    public static string ResolveOutputDirectory(string sourcePath, string? outputRoot = null)
        => OutputDirectoryResolver.ResolveTaskDirectory(sourcePath, outputRoot);

    private static void AppendVideoSteps(List<MediaJobStep> steps, IReadOnlyList<string> order,
        ParameterSet group, FileOverrides? overrides,
        string outputDirectory, string stem, string sourceExtension,
        string sourcePath, SubtitleStyle? subtitleStyle)
    {
        var video = WithSubtitle(MediaParameterResolver.ResolveVideo(group, overrides), sourcePath, subtitleStyle);
        var audio = MediaParameterResolver.ResolveAudio(group, overrides, isVideo: true);
        var transcode = MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpTranscode);

        foreach (var op in order)
        {
            if (!MediaParameterResolver.IsEnabled(group, overrides, op))
            {
                continue;
            }

            switch (op)
            {
                case MediaParameterValues.OpExtractAudio:
                    steps.Add(new MediaJobStep(
                        MediaStepKind.ExtractAudio,
                        Path.Combine(outputDirectory, $"{stem}.{audio.Extension}"),
                        Audio: audio));
                    break;

                case MediaParameterValues.OpTranscode:
                    steps.Add(new MediaJobStep(
                        MediaStepKind.VideoTranscode,
                        Path.Combine(outputDirectory, $"{stem}_transcode.{video.ContainerExtension}"),
                        video,
                        audio));
                    break;

                case MediaParameterValues.OpExtractSegments:
                    var extension = transcode ? video.ContainerExtension : sourceExtension;
                    AppendSegments(steps, outputDirectory, stem, extension,
                        MediaParameterResolver.Segments(group, overrides), video, audio);
                    break;
            }
        }
    }

    private static void AppendAudioSteps(List<MediaJobStep> steps, IReadOnlyList<string> order,
        ParameterSet group, FileOverrides? overrides,
        string outputDirectory, string stem, string sourceExtension)
    {
        var audio = MediaParameterResolver.ResolveAudio(group, overrides, isVideo: false);
        var transcode = MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpTranscode);

        foreach (var op in order)
        {
            if (!MediaParameterResolver.IsEnabled(group, overrides, op))
            {
                continue;
            }

            switch (op)
            {
                case MediaParameterValues.OpTranscode:
                    steps.Add(new MediaJobStep(
                        MediaStepKind.AudioTranscode,
                        Path.Combine(outputDirectory, $"{stem}_transcode.{audio.Extension}"),
                        Audio: audio));
                    break;

                case MediaParameterValues.OpExtractSegments:
                    var extension = transcode ? audio.Extension : sourceExtension;
                    AppendSegments(steps, outputDirectory, stem, extension,
                        MediaParameterResolver.Segments(group, overrides), null, audio);
                    break;
            }
        }
    }

    /// <summary>
    /// 内嵌 / 烧录找不到字幕文件时降级为「复制源字幕轨」，避免整条任务因为一个空参数失败。
    /// </summary>
    private static VideoTranscodeSettings WithSubtitle(VideoTranscodeSettings video, string sourcePath,
        SubtitleStyle? subtitleStyle)
    {
        if (video.Subtitles is not (SubtitleTrackMode.Embed or SubtitleTrackMode.Burn))
        {
            return video with { SubtitlePath = null, SubtitleBurnStyle = null };
        }

        var path = ResolveSubtitlePath(sourcePath, video.SubtitlePath);
        return path is null
            ? video with { Subtitles = SubtitleTrackMode.Copy, SubtitlePath = null, SubtitleBurnStyle = null }
            : video with { SubtitlePath = path, SubtitleBurnStyle = subtitleStyle ?? new SubtitleStyle() };
    }

    private static VideoTranscodeSettings? ForSegment(VideoTranscodeSettings? video) =>
        video is null
            ? null
            : video with
            {
                TargetWidth = null,
                TargetHeight = null,
                ScaleFilter = null,
                CropFilter = null,
                FrameRate = null,
                // 分段输出是中间产物，只做剪切，不再重复内嵌 / 烧录字幕。
                Subtitles = SubtitleTrackMode.Copy,
                SubtitlePath = null,
                SubtitleBurnStyle = null
            };

    private static void AppendSegments(List<MediaJobStep> steps, string outputDirectory, string stem,
        string extension, IReadOnlyList<SegmentRange> segments, VideoTranscodeSettings? video,
        AudioEncodingSettings? audio)
    {
        video = ForSegment(video);
        var index = 0;
        foreach (var segment in segments)
        {
            if (!MediaParameterResolver.TryParseTimecode(segment.Start, out var start) ||
                !MediaParameterResolver.TryParseTimecode(segment.End, out var end) ||
                end <= start)
            {
                continue;
            }

            index++;
            steps.Add(new MediaJobStep(
                MediaStepKind.CutSegment,
                Path.Combine(outputDirectory, $"{stem}_part{index}.{extension}"),
                video,
                audio,
                start,
                end));
        }
    }
}