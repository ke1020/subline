using Subline.Core;

namespace Subline.Media;

public interface IMediaJobPlanner
{
    MediaJobPlan? CreatePlan(BatchFileType type, string sourcePath, ParameterSet group, FileOverrides? overrides);
}

public sealed class MediaJobPlanner : IMediaJobPlanner
{
    public const string OutputFolderName = "Subline";

    public MediaJobPlan? CreatePlan(BatchFileType type, string sourcePath, ParameterSet group, FileOverrides? overrides)
    {
        if (type == BatchFileType.Subtitle || string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(sourcePath);
        var outputDirectory = ResolveOutputDirectory(fullPath);
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var sourceExtension = Path.GetExtension(fullPath).TrimStart('.');

        var steps = new List<MediaJobStep>();
        if (type == BatchFileType.Video)
        {
            AppendVideoSteps(steps, group, overrides, outputDirectory, stem, sourceExtension);
        }
        else
        {
            AppendAudioSteps(steps, group, overrides, outputDirectory, stem, sourceExtension);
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

    private static void AppendVideoSteps(List<MediaJobStep> steps, ParameterSet group, FileOverrides? overrides,
        string outputDirectory, string stem, string sourceExtension)
    {
        var video = MediaParameterResolver.ResolveVideo(group, overrides);
        var audio = MediaParameterResolver.ResolveAudio(group, overrides, isVideo: true);
        var transcode = MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpTranscode);

        if (transcode)
        {
            steps.Add(new MediaJobStep(
                MediaStepKind.VideoTranscode,
                Path.Combine(outputDirectory, $"{stem}_transcode.{video.ContainerExtension}"),
                video,
                audio));
        }

        if (MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpExtractSegments))
        {
            var segments = MediaParameterResolver.Segments(group, overrides);
            var extension = transcode ? video.ContainerExtension : sourceExtension;
            AppendSegments(steps, outputDirectory, stem, extension, segments, video, audio);
        }

        if (MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpExtractAudio))
        {
            steps.Add(new MediaJobStep(
                MediaStepKind.ExtractAudio,
                Path.Combine(outputDirectory, $"{stem}.{audio.Extension}"),
                Audio: audio));
        }
    }

    private static void AppendAudioSteps(List<MediaJobStep> steps, ParameterSet group, FileOverrides? overrides,
        string outputDirectory, string stem, string sourceExtension)
    {
        var audio = MediaParameterResolver.ResolveAudio(group, overrides, isVideo: false);
        var transcode = MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpTranscode);

        if (transcode)
        {
            steps.Add(new MediaJobStep(
                MediaStepKind.AudioTranscode,
                Path.Combine(outputDirectory, $"{stem}_transcode.{audio.Extension}"),
                Audio: audio));
        }

        if (MediaParameterResolver.IsEnabled(group, overrides, MediaParameterValues.OpExtractSegments))
        {
            var segments = MediaParameterResolver.Segments(group, overrides);
            var extension = transcode ? audio.Extension : sourceExtension;
            AppendSegments(steps, outputDirectory, stem, extension, segments, null, audio);
        }
    }

    private static void AppendSegments(List<MediaJobStep> steps, string outputDirectory, string stem,
        string extension, IReadOnlyList<SegmentRange> segments, VideoTranscodeSettings? video,
        AudioEncodingSettings? audio)
    {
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