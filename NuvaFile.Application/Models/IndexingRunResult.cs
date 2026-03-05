namespace NuvaFile.Application.Models;

public sealed record IndexingRunResult(
    int Added,
    int Updated,
    int Skipped,
    int Deleted,
    int Errors,
    TimeSpan Duration);
