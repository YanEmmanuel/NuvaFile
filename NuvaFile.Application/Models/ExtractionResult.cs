namespace NuvaFile.Application.Models;

public sealed record ExtractionResult(
    string Content,
    string ExtractionKind,
    bool Success,
    bool TimedOut,
    string? Error)
{
    public static ExtractionResult Ok(string content, string extractionKind)
        => new(content, extractionKind, true, false, null);

    public static ExtractionResult MetadataOnly(string extractionKind, string? error = null)
        => new(string.Empty, extractionKind, false, false, error);

    public static ExtractionResult Timeout(string extractionKind)
        => new(string.Empty, extractionKind, false, true, null);
}
