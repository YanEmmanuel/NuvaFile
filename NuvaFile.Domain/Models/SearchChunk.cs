using NuvaFile.Domain.Entities;

namespace NuvaFile.Domain.Models;

public sealed record SearchChunk(
    Guid ChunkId,
    Guid AssetId,
    AssetKind Kind,
    string FileName,
    string FilePath,
    string ParentPath,
    int DirectoryDepth,
    string Extension,
    long SizeBytes,
    DateTime LastWriteUtc,
    string ExtractionKind,
    string Content,
    float[] Embedding,
    float EmbeddingNorm);
