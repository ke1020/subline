namespace Subline.Ai.Text;

public sealed record TextEditProgress(int CompletedChunks, int TotalChunks, int EditCount)
{
    public double Fraction => TotalChunks <= 0 ? 1d : Math.Clamp((double)CompletedChunks / TotalChunks, 0d, 1d);
}