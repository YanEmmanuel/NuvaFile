using NuvaFile.Domain.Models;

namespace NuvaFile.Application.Models;

public sealed record SearchIndexSnapshot(
    SearchChunk[] Chunks,
    IReadOnlyDictionary<Guid, SearchChunk> ChunksById,
    DateTimeOffset LoadedAtUtc)
{
    public static SearchIndexSnapshot Empty { get; } =
        new([], new Dictionary<Guid, SearchChunk>(), DateTimeOffset.MinValue);
}
