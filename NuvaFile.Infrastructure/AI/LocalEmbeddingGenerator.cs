using NuvaFile.Domain.Interfaces;
using SmartComponents.LocalEmbeddings;

namespace NuvaFile.Infrastructure.AI;

public class LocalEmbeddingGenerator : IEmbeddingGenerator, IDisposable
{
    private readonly LocalEmbedder _embedder;
    private readonly object _sync = new();

    public LocalEmbeddingGenerator()
    {
        _embedder = new LocalEmbedder(caseSensitive: false);
    }

    public float[] Generate(string text)
    {
        lock (_sync)
        {
            var embedding = _embedder.Embed(text);

            return embedding.Values.ToArray();
        }
    }

    public void Dispose()
    {
        _embedder.Dispose();
    }
}
