namespace NuvaFile.Domain.Models;

public sealed record RepositoryStats(
    int AssetCount,
    int FileCount,
    int FolderCount,
    int ChunkCount,
    DateTime? LastIndexedAtUtc);
