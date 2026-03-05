using NuvaFile.Domain.Entities;

namespace NuvaFile.Application.Models;

public sealed record SemanticSearchResult(
    Guid AssetId,
    Guid ChunkId,
    AssetKind AssetKind,
    string FileName,
    string FilePath,
    string ParentPath,
    string Extension,
    long SizeBytes,
    DateTime LastWriteUtc,
    string ExtractionKind,
    string Snippet,
    double Score,
    double SemanticScore,
    double LexicalScore);
