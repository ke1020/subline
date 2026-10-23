using Subline.Ai.Speech;
using Subline.Core;

namespace Subline.Ai.Text;

public interface ITextEditService
{
    Task<TextEditResult> EditAsync(
        IReadOnlyList<SubtitleCue> cues,
        TextEditSettings settings,
        IProgress<TextEditProgress>? progress,
        CancellationToken cancellationToken);
}

public sealed record TextEditResult(
    IReadOnlyList<SubtitleCue> Cues,
    int EditCount,
    int RejectedEdits,
    int FailedChunks,
    int TotalChunks)
{
    public bool HasChanges => EditCount > 0;
}