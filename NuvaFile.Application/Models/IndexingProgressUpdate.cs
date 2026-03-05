namespace NuvaFile.Application.Models;

public sealed record IndexingProgressUpdate(
    string Stage,
    string CurrentFilePath,
    int ProcessedFiles,
    int Added,
    int Updated,
    int Skipped,
    int Errors,
    int TotalEntries = 0);
