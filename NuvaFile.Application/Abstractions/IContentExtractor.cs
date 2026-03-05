using NuvaFile.Application.Models;

namespace NuvaFile.Application.Abstractions;

public interface IContentExtractor
{
    ExtractionDependenciesStatus GetDependenciesStatus();
    Task<ExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default);
}
