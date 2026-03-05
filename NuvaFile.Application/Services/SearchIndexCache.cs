using NuvaFile.Application.Models;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Domain.Models;

namespace NuvaFile.Application.Services;

public sealed class SearchIndexCache
{
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private SearchIndexSnapshot _snapshot = SearchIndexSnapshot.Empty;
    private long _version;
    private long _loadedVersion = -1;

    public void Invalidate()
    {
        Interlocked.Increment(ref _version);
    }

    public async Task<SearchIndexSnapshot> GetSnapshotAsync(
        IAssetRepository repository,
        CancellationToken cancellationToken = default)
    {
        var currentVersion = Interlocked.Read(ref _version);
        var loadedVersion = Interlocked.Read(ref _loadedVersion);
        var currentSnapshot = Volatile.Read(ref _snapshot);

        if (loadedVersion == currentVersion)
        {
            return currentSnapshot;
        }

        await _reloadGate.WaitAsync(cancellationToken);
        try
        {
            currentVersion = Interlocked.Read(ref _version);
            loadedVersion = Interlocked.Read(ref _loadedVersion);
            currentSnapshot = Volatile.Read(ref _snapshot);

            if (loadedVersion == currentVersion)
            {
                return currentSnapshot;
            }

            await repository.InitializeAsync(cancellationToken);
            var chunks = await repository.GetAllChunksAsync(cancellationToken);
            var chunkArray = chunks.ToArray();
            var byId = chunkArray.ToDictionary(chunk => chunk.ChunkId);
            var snapshot = new SearchIndexSnapshot(chunkArray, byId, DateTimeOffset.UtcNow);
            Volatile.Write(ref _snapshot, snapshot);
            Interlocked.Exchange(ref _loadedVersion, currentVersion);
            return snapshot;
        }
        finally
        {
            _reloadGate.Release();
        }
    }
}
