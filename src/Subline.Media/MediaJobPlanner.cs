using Subline.Core;

namespace Subline.Media;

public interface IMediaJobPlanner
{
    MediaJobPlan? CreatePlan(BatchFileType type, string sourcePath, ParameterSet group, FileOverrides? overrides,
        IReadOnlyList<string>? sectionOrder = null);
}

public sealed class MediaJobPlanner : IMediaJobPlanner
{
    public const string OutputFolderName = "Subline";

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
        IReadOnlyList<string>? sectionOrder = null)
    {
        if (type == BatchFileType.Subtitle || string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(sourcePath);
        var outputDirectory = ResolveOutputDirectory(fullPath);
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var sourceExtension = Path.GetExtension(fullPath).TrimStart('.');

        var order = sectionOrder is { Count: > 0 }
            ? sectionOrder
            : type == BatchFileType.Video ? VideoOrder : AudioOrder;

        var steps = new List<MediaJobStep>();
        if (type == BatchFileType.Video)
        {
            AppendVideoSteps(steps, order, group, overrides, outputDirectory, stem, sourceExtension);
        }
        else
        {
            AppendAudioSteps(steps, order, group, overrides, outputDirectory, stem, sourceExtension);
        }

        return steps.Count == 0 ? null : new MediaJobPlan(fullPath, outputDirectory, steps);
    }

    public static string ResolveOutputDirectory(string sourcePath)
    {
        var directory = Path.GetDirectoryName(sourcePath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }

        return Path.Combine(directory, OutputFolderName);
    }

    private static void AppendVideoSteps(List<MediaJobStep> steps, IReadOnlyList<string> order,
        ParameterSet group, FileOverrides? overrides,
        string outputDirectory, string stem, string sourceExtension)
    {
        var video = MediaParameterResolver.ResolveVideo(group, overrides);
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

    private static VideoTranscodeSettings? ForSegment(VideoTranscodeSettings? video) =>
        video is null
            ? null
            : video with
            {
                TargetWidth = null,
                TargetHeight = null,
                ScaleFilter = null,
                CropFilter = null,
                FrameRate = null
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