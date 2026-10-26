using Subline.Core;

namespace Subline.Media;

/// <summary>把一次「音视频合并」编辑态翻译成单步骤的媒体计划。</summary>
public interface IMergePlanner
{
    MediaJobPlan CreatePlan(MergeJob job, string? outputRoot = null);
}

public sealed class MergeJobPlanner : IMergePlanner
{
    public MediaJobPlan CreatePlan(MergeJob job, string? outputRoot = null)
    {
        var normalized = job.Normalized();
        var source = Path.GetFullPath(normalized.VideoPath);
        var outputDirectory = OutputDirectoryResolver.ResolveTaskDirectory(source, outputRoot);
        var step = new MediaJobStep(
            MediaStepKind.Merge,
            Path.Combine(outputDirectory, normalized.OutputFileName),
            Merge: MergeRenderSettings.Create(normalized));

        return new MediaJobPlan(source, outputDirectory, new[] { step });
    }
}
