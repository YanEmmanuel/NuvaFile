using NuvaFile.Domain.Entities;
using NuvaFile.Domain.Models;

namespace NuvaFile.Domain.Interfaces;

public interface IAssetRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<AssetFingerprint?> GetAssetFingerprintAsync(string filePath, CancellationToken cancellationToken = default);
    Task<List<AssetFingerprint>> GetAllAssetFingerprintsAsync(CancellationToken cancellationToken = default);
    Task UpdateAssetMetadataAsync(
        Guid assetId,
        AssetKind kind,
        string fileName,
        string parentPath,
        int directoryDepth,
        string extension,
        long sizeBytes,
        DateTime lastWriteUtc,
        string contentHash,
        DateTime indexedAtUtc,
        CancellationToken cancellationToken = default);
    Task UpsertAssetAsync(
        DigitalAsset asset,
        IReadOnlyList<AssetChunk> chunks,
        CancellationToken cancellationToken = default);
    Task<int> RemoveAssetsNotInAsync(
        IReadOnlyCollection<string> existingPaths,
        CancellationToken cancellationToken = default);
    Task<List<SearchChunk>> GetAllChunksAsync(CancellationToken cancellationToken = default);
    Task<List<LexicalChunkHit>> SearchLexicalAsync(
        string query,
        int limit,
        LexicalSearchOptions? options = null,
        CancellationToken cancellationToken = default);
    Task<RepositoryStats> GetStatsAsync(CancellationToken cancellationToken = default);
    Task ResetAsync(CancellationToken cancellationToken = default);
}
