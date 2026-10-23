namespace Subline.Core;

public sealed record TextEditSettings(
    int MaxCharsPerChunk = 1200,
    double MinConfidence = 0.85,
    double MaxEditRatio = 0.30,
    string? Glossary = null,
    string Language = "auto");