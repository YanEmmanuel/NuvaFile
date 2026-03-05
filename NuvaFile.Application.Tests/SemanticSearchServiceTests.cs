using NuvaFile.Application.Models;
using NuvaFile.Application.Services;
using NuvaFile.Domain.Entities;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Domain.Models;
using Xunit;

namespace NuvaFile.Application.Tests;

public class SemanticSearchServiceTests
{
    [Fact]
    public async Task SearchAsync_AppliesKindFilter_ForFolders()
    {
        var fileChunk = CreateChunk(AssetKind.File, "contrato.pdf", "/home/user/docs/contrato.pdf", DateTime.UtcNow.AddDays(-3), ".pdf", "pdf_text");
        var folderChunk = CreateChunk(AssetKind.Folder, "contratos", "/home/user/docs/contratos", DateTime.UtcNow.AddDays(-1), string.Empty, "folder_metadata");

        var repository = new FakeRepository(
            [fileChunk, folderChunk],
            new Dictionary<Guid, double>
            {
                [fileChunk.ChunkId] = -0.2,
                [folderChunk.ChunkId] = -0.3
            });

        var service = BuildService(repository);

        var options = new SearchQueryOptions(
            "contrato",
            SearchSortMode.Relevance,
            SearchMode.Hybrid,
            0.0,
            new SearchFilters(Kind: AssetKind.Folder));

        var results = await service.SearchAsync(options);

        Assert.Single(results);
        Assert.Equal(AssetKind.Folder, results[0].AssetKind);
    }

    [Fact]
    public async Task SearchAsync_SortsByLastWriteDesc_WhenRequested()
    {
        var older = CreateChunk(AssetKind.File, "relatorio-antigo.txt", "/home/user/relatorio-antigo.txt", DateTime.UtcNow.AddDays(-10), ".txt", "text");
        var newer = CreateChunk(AssetKind.File, "relatorio-novo.txt", "/home/user/relatorio-novo.txt", DateTime.UtcNow.AddDays(-1), ".txt", "text");

        var repository = new FakeRepository(
            [older, newer],
            new Dictionary<Guid, double>
            {
                [older.ChunkId] = -0.4,
                [newer.ChunkId] = -0.4
            });

        var service = BuildService(repository);

        var options = new SearchQueryOptions(
            "relatorio",
            SearchSortMode.LastWriteDesc,
            SearchMode.Lexical,
            0.0,
            new SearchFilters());

        var results = await service.SearchAsync(options);

        Assert.Equal(2, results.Count);
        Assert.Equal("relatorio-novo.txt", results[0].FileName);
        Assert.Equal("relatorio-antigo.txt", results[1].FileName);
    }

    [Fact]
    public async Task SearchAsync_RespectsScoreMin()
    {
        var chunk = CreateChunk(AssetKind.File, "dados.txt", "/home/user/dados.txt", DateTime.UtcNow, ".txt", "text");
        var repository = new FakeRepository(
            [chunk],
            new Dictionary<Guid, double>
            {
                [chunk.ChunkId] = -120.0
            });

        var service = BuildService(repository);

        var options = new SearchQueryOptions(
            "consulta",
            SearchSortMode.Relevance,
            SearchMode.Lexical,
            0.8,
            new SearchFilters());

        var results = await service.SearchAsync(options);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_ExtractsMeaningFromNaturalLanguageQuery()
    {
        var pacoca = CreateChunk(
            AssetKind.File,
            "receita-pacoca.txt",
            "/home/user/doces/receita-pacoca.txt",
            DateTime.UtcNow,
            ".txt",
            "text",
            "receita caseira de paçoca com amendoim");
        var unrelated = CreateChunk(
            AssetKind.File,
            "relatorio.txt",
            "/home/user/financeiro/relatorio.txt",
            DateTime.UtcNow,
            ".txt",
            "text",
            "fechamento financeiro do mes");

        var repository = new FakeRepository(
            [pacoca, unrelated],
            new Dictionary<Guid, double>
            {
                [pacoca.ChunkId] = -0.1,
                [unrelated.ChunkId] = -20.0
            });

        var service = BuildService(repository);

        var results = await service.SearchAsync(new SearchQueryOptions(
            "quero paçoca",
            SearchSortMode.Relevance,
            SearchMode.Lexical,
            0.0,
            new SearchFilters()));

        Assert.NotEmpty(results);
        Assert.Equal("receita-pacoca.txt", results[0].FileName);
    }

    [Fact]
    public async Task SearchAsync_HandlesSimpleTrailingTypo()
    {
        var pacoca = CreateChunk(
            AssetKind.File,
            "pacoca.docx",
            "/home/user/doces/pacoca.docx",
            DateTime.UtcNow,
            ".docx",
            "office",
            "pacoca cremosa e doce de amendoim");

        var repository = new FakeRepository(
            [pacoca],
            new Dictionary<Guid, double>
            {
                [pacoca.ChunkId] = -0.1
            });

        var service = BuildService(repository);

        var results = await service.SearchAsync(new SearchQueryOptions(
            "quero paçocae",
            SearchSortMode.Relevance,
            SearchMode.Lexical,
            0.0,
            new SearchFilters()));

        Assert.Single(results);
        Assert.Equal("pacoca.docx", results[0].FileName);
    }

    private static SemanticSearchService BuildService(IAssetRepository repository)
    {
        var options = new IndexerOptions
        {
            TopK = 20,
            MinScore = 0.0,
            QueryEmbeddingCacheSize = 32
        };

        return new SemanticSearchService(
            repository,
            new FakeEmbeddingGenerator(),
            options,
            new SearchIndexCache());
    }

    private static SearchChunk CreateChunk(
        AssetKind kind,
        string fileName,
        string filePath,
        DateTime lastWrite,
        string extension,
        string extractionKind,
        string? content = null)
    {
        return new SearchChunk(
            Guid.NewGuid(),
            Guid.NewGuid(),
            kind,
            fileName,
            filePath,
            Path.GetDirectoryName(filePath) ?? string.Empty,
            1,
            extension,
            kind == AssetKind.Folder ? 0 : 1200,
            lastWrite,
            extractionKind,
            content ?? $"conteudo de {fileName}",
            [0.8f, 0.2f],
            0.82462114f);
    }

    private sealed class FakeEmbeddingGenerator : IEmbeddingGenerator
    {
        public float[] Generate(string text)
        {
            return text.Contains("relatorio", StringComparison.OrdinalIgnoreCase)
                ? [0.8f, 0.2f]
                : [0.2f, 0.8f];
        }
    }

    private sealed class FakeRepository : IAssetRepository
    {
        private readonly List<SearchChunk> _chunks;
        private readonly Dictionary<Guid, double> _lexicalScores;

        public FakeRepository(List<SearchChunk> chunks, Dictionary<Guid, double> lexicalScores)
        {
            _chunks = chunks;
            _lexicalScores = lexicalScores;
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<AssetFingerprint?> GetAssetFingerprintAsync(string filePath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<AssetFingerprint?>(null);
        }

        public Task<List<AssetFingerprint>> GetAllAssetFingerprintsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new List<AssetFingerprint>());
        }

        public Task UpdateAssetMetadataAsync(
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
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task UpsertAssetAsync(DigitalAsset asset, IReadOnlyList<AssetChunk> chunks, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<int> RemoveAssetsNotInAsync(IReadOnlyCollection<string> existingPaths, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(0);
        }

        public Task<List<SearchChunk>> GetAllChunksAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_chunks);
        }

        public Task<List<LexicalChunkHit>> SearchLexicalAsync(
            string query,
            int limit,
            LexicalSearchOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var filtered = _chunks.AsEnumerable();

            if (options?.Kind is not null)
            {
                filtered = filtered.Where(chunk => chunk.Kind == options.Kind.Value);
            }

            if (!string.IsNullOrWhiteSpace(options?.Extension))
            {
                var extension = options.Extension!.StartsWith(".", StringComparison.Ordinal) ? options.Extension : $".{options.Extension}";
                filtered = filtered.Where(chunk => string.Equals(chunk.Extension, extension, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(options?.PathContains))
            {
                filtered = filtered.Where(chunk => chunk.FilePath.Contains(options.PathContains, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(options?.ExtractionKind))
            {
                filtered = filtered.Where(chunk => chunk.ExtractionKind.Contains(options.ExtractionKind, StringComparison.OrdinalIgnoreCase));
            }

            var queryTokens = query
                .Split(" OR ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => value.Replace("*", string.Empty, StringComparison.Ordinal))
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (queryTokens.Count > 0)
            {
                filtered = filtered.Where(chunk =>
                {
                    var haystack = $"{chunk.FileName} {chunk.FilePath} {chunk.Content}";
                    return queryTokens.Any(token => haystack.Contains(token, StringComparison.OrdinalIgnoreCase));
                });
            }

            var hits = filtered
                .Select(chunk => new LexicalChunkHit(chunk.ChunkId, _lexicalScores.TryGetValue(chunk.ChunkId, out var score) ? score : -5.0))
                .Take(limit)
                .ToList();

            return Task.FromResult(hits);
        }

        public Task<RepositoryStats> GetStatsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new RepositoryStats(0, 0, 0, 0, null));
        }

        public Task ResetAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
