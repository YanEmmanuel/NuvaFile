namespace NuvaFile.Domain.Interfaces;

public interface IEmbeddingGenerator
{
    float[] Generate(string text);
}