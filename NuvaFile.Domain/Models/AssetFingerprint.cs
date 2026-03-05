using NuvaFile.Domain.Entities;

namespace NuvaFile.Domain.Models;

public sealed record AssetFingerprint(
    Guid Id,
    AssetKind Kind,
    string FilePath,
    string ParentPath,
    int DirectoryDepth,
    string FileName,
    string Extension,
    long SizeBytes,
    DateTime LastWriteUtc,
    string ContentHash);
