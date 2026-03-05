namespace NuvaFile.Domain.Entities;

public class AssetChunk
{
    public AssetChunk(Guid assetId, int chunkIndex, string content, float[] embedding, float embeddingNorm)
    {
        Id = Guid.NewGuid();
        AssetId = assetId;
        ChunkIndex = chunkIndex;
        Content = content;
        Embedding = embedding;
        EmbeddingNorm = embeddingNorm;
    }

    private AssetChunk()
    {
        Content = string.Empty;
        Embedding = Array.Empty<float>();
    }

    public Guid Id { get; private set; }
    public Guid AssetId { get; private set; }
    public DigitalAsset Asset { get; private set; } = null!;
    public int ChunkIndex { get; private set; }
    public string Content { get; private set; }
    public float[] Embedding { get; private set; }
    public float EmbeddingNorm { get; private set; }
}
