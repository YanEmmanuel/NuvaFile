using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NuvaFile.Application.Models;
using NuvaFile.Domain.Entities;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Domain.Models;

namespace NuvaFile.Application.Services;

public class SemanticSearchService
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "a", "o", "os", "as", "de", "do", "da", "dos", "das", "e", "ou", "em", "no", "na", "nos", "nas",
        "um", "uma", "uns", "umas", "por", "para", "com", "sem", "que", "the", "and", "or", "to", "of", "in"
    };

    private static readonly HashSet<string> IntentWords = new(StringComparer.Ordinal)
    {
        "quero", "queria", "quiser", "preciso", "procuro", "procurando", "achar", "ache", "acha",
        "buscar", "busca", "mostra", "mostrar", "me", "mim", "tem", "tenho", "tinha", "sobre",
        "ver", "algum", "alguma", "alguns", "algumas", "favor", "pra", "pro", "tipo", "coisa",
        "coisas", "arquivo", "arquivos", "documento", "documentos", "pasta", "pastas", "onde",
        "cade", "cadê", "qual", "quais", "seria", "ia", "poderia"
    };

    private readonly IAssetRepository _repository;
    private readonly IEmbeddingGenerator _embeddingGenerator;
    private readonly IndexerOptions _options;
    private readonly SearchIndexCache _searchIndexCache;
    private readonly ConcurrentDictionary<string, float[]> _queryEmbeddingCache;
    private readonly object _cacheTrimLock = new();

    public SemanticSearchService(
        IAssetRepository repository,
        IEmbeddingGenerator embeddingGenerator,
        IndexerOptions options,
        SearchIndexCache searchIndexCache)
    {
        _repository = repository;
        _embeddingGenerator = embeddingGenerator;
        _options = options;
        _searchIndexCache = searchIndexCache;
        _queryEmbeddingCache = new ConcurrentDictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<List<SemanticSearchResult>> SearchAsync(SearchQueryOptions options, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.Query))
        {
            return [];
        }

        var query = AnalyzeQuery(options.Query);
        if (query.SearchTokens.Count == 0)
        {
            return [];
        }

        var snapshot = await _searchIndexCache.GetSnapshotAsync(_repository, cancellationToken);
        if (snapshot.Chunks.Length == 0)
        {
            return [];
        }

        var filteredChunks = snapshot.Chunks
            .Where(chunk => MatchesFilters(chunk, options.Filters))
            .ToArray();

        if (filteredChunks.Length == 0)
        {
            return [];
        }

        var lexicalMap = options.SearchMode == SearchMode.Semantic
            ? new Dictionary<Guid, double>()
            : await BuildLexicalScoreMapAsync(query, options.Filters, cancellationToken);

        float[] queryEmbedding;
        float queryNorm;

        if (options.SearchMode == SearchMode.Lexical)
        {
            queryEmbedding = [];
            queryNorm = 0f;
        }
        else
        {
            queryEmbedding = GetOrCreateQueryEmbedding(query.SemanticQuery);
            queryNorm = ComputeNorm(queryEmbedding);
        }

        var ranked = RankCandidates(
            filteredChunks,
            options,
            query,
            lexicalMap,
            queryEmbedding,
            queryNorm,
            cancellationToken);

        var scoreThreshold = options.ScoreMin ?? _options.MinScore;

        var sorted = options.SortMode == SearchSortMode.LastWriteDesc
            ? ranked.OrderByDescending(value => value.LastWriteUtc).ThenByDescending(value => value.Score)
            : ranked.OrderByDescending(value => value.Score);

        return sorted
            .Where(value => value.Score >= scoreThreshold)
            .Take(_options.TopK)
            .Select(value => new SemanticSearchResult(
                value.AssetId,
                value.ChunkId,
                value.AssetKind,
                value.FileName,
                value.FilePath,
                value.ParentPath,
                value.Extension,
                value.SizeBytes,
                value.LastWriteUtc,
                value.ExtractionKind,
                BuildSnippet(value.Content, query.PrimaryTokens),
                value.Score,
                value.SemanticScore,
                value.LexicalScore))
            .ToList();
    }

    private List<RankedChunkCandidate> RankCandidates(
        IReadOnlyList<SearchChunk> chunks,
        SearchQueryOptions options,
        QueryAnalysis query,
        IReadOnlyDictionary<Guid, double> lexicalMap,
        float[] queryEmbedding,
        float queryNorm,
        CancellationToken cancellationToken)
    {
        var bestByAsset = new Dictionary<Guid, RankedChunkCandidate>();
        var mergeLock = new object();

        var maxDegree = Math.Max(1, Environment.ProcessorCount - 1);
        var chunkSize = Math.Max(256, chunks.Count / (maxDegree * 4));
        var partitioner = Partitioner.Create(0, chunks.Count, chunkSize);

        var isExactLike = IsExactLikeQuery(query.KeywordPhrase, query.PrimaryTokens);

        Parallel.ForEach(
            partitioner,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = maxDegree
            },
            () => new Dictionary<Guid, RankedChunkCandidate>(),
            (range, _, localBest) =>
            {
                for (var index = range.Item1; index < range.Item2; index++)
                {
                    var chunk = chunks[index];
                    lexicalMap.TryGetValue(chunk.ChunkId, out var lexicalScore);

                    var exactBoost = ComputeExactBoost(chunk, query.KeywordPhrase, query.SearchTokens);
                    var conceptBoost = ComputeConceptBoost(chunk, query.SearchTokens, query.PrimaryTokens);
                    var fileNameBonus = ContainsAnyToken($"{chunk.FileName} {chunk.FilePath}", query.PrimaryTokens) ? 1d : 0d;

                    var semanticScore = options.SearchMode == SearchMode.Lexical
                        ? 0d
                        : CosineSimilarity(queryEmbedding, queryNorm, chunk.Embedding, chunk.EmbeddingNorm);

                    var finalScore = ComputeFinalScore(
                        options.SearchMode,
                        isExactLike,
                        lexicalScore,
                        semanticScore,
                        exactBoost,
                        conceptBoost,
                        fileNameBonus);

                    var candidate = new RankedChunkCandidate(
                        chunk.AssetId,
                        chunk.ChunkId,
                        chunk.Kind,
                        chunk.FileName,
                        chunk.FilePath,
                        chunk.ParentPath,
                        chunk.Extension,
                        chunk.SizeBytes,
                        chunk.LastWriteUtc,
                        chunk.ExtractionKind,
                        chunk.Content,
                        finalScore,
                        semanticScore,
                        lexicalScore);

                    if (!localBest.TryGetValue(chunk.AssetId, out var existing) || candidate.Score > existing.Score)
                    {
                        localBest[chunk.AssetId] = candidate;
                    }
                }

                return localBest;
            },
            localBest =>
            {
                lock (mergeLock)
                {
                    foreach (var (assetId, candidate) in localBest)
                    {
                        if (!bestByAsset.TryGetValue(assetId, out var existing) || candidate.Score > existing.Score)
                        {
                            bestByAsset[assetId] = candidate;
                        }
                    }
                }
            });

        return bestByAsset.Values.ToList();
    }

    private static double ComputeFinalScore(
        SearchMode mode,
        bool isExactLike,
        double lexicalScore,
        double semanticScore,
        double exactBoost,
        double conceptBoost,
        double fileNameBonus)
    {
        return mode switch
        {
            SearchMode.Lexical => 0.65d * Math.Max(lexicalScore, exactBoost) + 0.25d * conceptBoost + 0.10d * fileNameBonus,
            SearchMode.Semantic => 0.70d * semanticScore + 0.20d * conceptBoost + 0.05d * exactBoost + 0.05d * fileNameBonus,
            _ when isExactLike => 0.50d * Math.Max(lexicalScore, exactBoost) + 0.20d * semanticScore + 0.20d * conceptBoost + 0.10d * fileNameBonus,
            _ => 0.35d * lexicalScore + 0.35d * semanticScore + 0.20d * conceptBoost + 0.10d * fileNameBonus
        };
    }

    private static double ComputeExactBoost(SearchChunk chunk, string normalizedQuery, IReadOnlyList<string> tokens)
    {
        var fileName = NormalizeForTokenization(chunk.FileName);
        var filePath = NormalizeForTokenization(chunk.FilePath);

        if (fileName.Equals(normalizedQuery, StringComparison.Ordinal))
        {
            return 1d;
        }

        if (filePath.Equals(normalizedQuery, StringComparison.Ordinal))
        {
            return 0.95d;
        }

        if (fileName.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return 0.90d;
        }

        if (filePath.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return 0.80d;
        }

        if (tokens.Count > 0 && tokens.All(token => fileName.Contains(token, StringComparison.Ordinal) || filePath.Contains(token, StringComparison.Ordinal)))
        {
            return 0.72d;
        }

        return 0d;
    }

    private static double ComputeConceptBoost(SearchChunk chunk, IReadOnlyList<string> searchTokens, IReadOnlyList<string> primaryTokens)
    {
        var tokens = primaryTokens.Count > 0 ? primaryTokens : searchTokens;
        if (tokens.Count == 0)
        {
            return 0d;
        }

        var haystack = NormalizeForTokenization($"{chunk.FileName} {chunk.FilePath} {chunk.Content}");
        var score = 0d;

        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.Ordinal))
            {
                score += 1d;
                continue;
            }

            if (token.Length >= 5 && haystack.Contains(token[..^1], StringComparison.Ordinal))
            {
                score += 0.72d;
            }
        }

        return Math.Min(1d, score / Math.Max(1, tokens.Count));
    }

    private async Task<Dictionary<Guid, double>> BuildLexicalScoreMapAsync(
        QueryAnalysis query,
        SearchFilters? filters,
        CancellationToken cancellationToken)
    {
        var lexicalMap = new Dictionary<Guid, double>();
        if (string.IsNullOrWhiteSpace(query.FtsQuery))
        {
            return lexicalMap;
        }

        var lexicalOptions = BuildLexicalSearchOptions(filters);
        var hits = await _repository.SearchLexicalAsync(query.FtsQuery, 1200, lexicalOptions, cancellationToken);
        foreach (var hit in hits)
        {
            var raw = Math.Abs(hit.RawScore);
            var normalized = 1d / (1d + raw);
            lexicalMap[hit.ChunkId] = Math.Min(1d, normalized);
        }

        return lexicalMap;
    }

    private static LexicalSearchOptions? BuildLexicalSearchOptions(SearchFilters? filters)
    {
        if (filters is null)
        {
            return null;
        }

        return new LexicalSearchOptions(
            filters.Kind,
            filters.Extension,
            filters.SourceKind,
            filters.PathContains);
    }

    private static bool MatchesFilters(SearchChunk chunk, SearchFilters? filters)
    {
        if (filters is null)
        {
            return true;
        }

        if (filters.Kind is not null && chunk.Kind != filters.Kind.Value)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filters.Extension))
        {
            var extension = NormalizeExtension(filters.Extension!);
            if (!string.Equals(chunk.Extension, extension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(filters.PathContains) &&
            !chunk.FilePath.Contains(filters.PathContains.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (filters.ModifiedFromUtc is not null && chunk.LastWriteUtc < filters.ModifiedFromUtc.Value)
        {
            return false;
        }

        if (filters.ModifiedToUtc is not null && chunk.LastWriteUtc > filters.ModifiedToUtc.Value)
        {
            return false;
        }

        if (filters.SizeMinBytes is not null && chunk.SizeBytes < filters.SizeMinBytes.Value)
        {
            return false;
        }

        if (filters.SizeMaxBytes is not null && chunk.SizeBytes > filters.SizeMaxBytes.Value)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filters.SourceKind) &&
            !chunk.ExtractionKind.Contains(filters.SourceKind.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool IsExactLikeQuery(string query, IReadOnlyList<string> tokens)
    {
        return query.Length <= 64 && tokens.Count <= 3;
    }

    private static bool ContainsAnyToken(string content, IReadOnlyList<string> tokens)
    {
        var normalizedContent = NormalizeForTokenization(content);

        for (var index = 0; index < tokens.Count; index++)
        {
            if (normalizedContent.Contains(tokens[index], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static QueryAnalysis AnalyzeQuery(string query)
    {
        var normalized = NormalizeForTokenization(query.Trim());
        var allTokens = TokenizeAll(normalized);
        if (allTokens.Count == 0)
        {
            return new QueryAnalysis(normalized, normalized, normalized, [], [], string.Empty);
        }

        var primaryTokens = allTokens
            .Where(value => !Stopwords.Contains(value))
            .Where(value => !IntentWords.Contains(value))
            .ToList();

        if (primaryTokens.Count == 0)
        {
            primaryTokens = allTokens
                .Where(value => !Stopwords.Contains(value))
                .ToList();
        }

        if (primaryTokens.Count == 0)
        {
            primaryTokens = allTokens;
        }

        var searchTokens = ExpandTokens(primaryTokens);
        var semanticQuery = string.Join(' ', primaryTokens);
        if (semanticQuery.Length == 0)
        {
            semanticQuery = normalized;
        }

        return new QueryAnalysis(
            normalized,
            semanticQuery,
            semanticQuery,
            primaryTokens,
            searchTokens,
            BuildFtsQuery(searchTokens));
    }

    private static List<string> TokenizeAll(string input)
    {
        return Regex.Matches(input.ToLowerInvariant(), "[\\p{L}\\p{N}]+")
            .Select(match => match.Value)
            .Where(value => value.Length > 1)
            .Distinct()
            .ToList();
    }

    private static List<string> ExpandTokens(IReadOnlyList<string> tokens)
    {
        var expanded = new HashSet<string>(StringComparer.Ordinal);

        foreach (var token in tokens)
        {
            AddVariant(expanded, token);

            if (token.Length >= 5)
            {
                AddVariant(expanded, token[..^1]);
            }

            if (token.Length >= 4 && !token.EndsWith("s", StringComparison.Ordinal))
            {
                AddVariant(expanded, $"{token}s");
            }

            if (token.EndsWith("s", StringComparison.Ordinal) && token.Length >= 5)
            {
                AddVariant(expanded, token[..^1]);
            }

            if (token.EndsWith("es", StringComparison.Ordinal) && token.Length >= 6)
            {
                AddVariant(expanded, token[..^2]);
            }

            if (token.EndsWith("ae", StringComparison.Ordinal) && token.Length >= 6)
            {
                AddVariant(expanded, $"{token[..^2]}a");
            }
        }

        return expanded.ToList();
    }

    private static void AddVariant(HashSet<string> set, string token)
    {
        if (!string.IsNullOrWhiteSpace(token) && token.Length > 1)
        {
            set.Add(token);
        }
    }

    private static string NormalizeForTokenization(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = input.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);

        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder
            .ToString()
            .Normalize(NormalizationForm.FormC)
            .ToLowerInvariant();
    }

    private static string BuildFtsQuery(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(" OR ", tokens.Select(value => $"{EscapeFtsToken(value)}*"));
    }

    private static string EscapeFtsToken(string token)
    {
        return token.Replace("\"", string.Empty);
    }

    private static string BuildSnippet(string content, IReadOnlyList<string> tokens)
    {
        var normalized = ChunkingService.NormalizeWhitespace(content);
        if (normalized.Length <= 220)
        {
            return normalized;
        }

        var lower = NormalizeForTokenization(normalized);
        var index = -1;

        for (var tokenIndex = 0; tokenIndex < tokens.Count; tokenIndex++)
        {
            index = lower.IndexOf(tokens[tokenIndex], StringComparison.Ordinal);
            if (index >= 0)
            {
                break;
            }
        }

        if (index < 0)
        {
            return normalized[..220];
        }

        var start = Math.Max(0, index - 80);
        var length = Math.Min(220, normalized.Length - start);
        return normalized.Substring(start, length);
    }

    private static double CosineSimilarity(
        float[] queryVector,
        float queryNorm,
        float[] documentVector,
        float documentNorm)
    {
        if (queryVector.Length != documentVector.Length)
        {
            return 0d;
        }

        var denominator = queryNorm * documentNorm;
        if (denominator <= 0d)
        {
            return 0d;
        }

        double dot = 0d;
        for (var index = 0; index < queryVector.Length; index++)
        {
            dot += queryVector[index] * documentVector[index];
        }

        return dot / denominator;
    }

    private static float ComputeNorm(float[] vector)
    {
        double sum = 0d;
        foreach (var value in vector)
        {
            sum += value * value;
        }

        return (float)Math.Sqrt(sum);
    }

    private readonly record struct RankedChunkCandidate(
        Guid AssetId,
        Guid ChunkId,
        AssetKind AssetKind,
        string FileName,
        string FilePath,
        string ParentPath,
        string Extension,
        long SizeBytes,
        DateTime LastWriteUtc,
        string ExtractionKind,
        string Content,
        double Score,
        double SemanticScore,
        double LexicalScore);

    private readonly record struct QueryAnalysis(
        string NormalizedQuery,
        string SemanticQuery,
        string KeywordPhrase,
        IReadOnlyList<string> PrimaryTokens,
        IReadOnlyList<string> SearchTokens,
        string FtsQuery);

    private float[] GetOrCreateQueryEmbedding(string query)
    {
        if (_queryEmbeddingCache.TryGetValue(query, out var cached))
        {
            return cached;
        }

        var embedding = _embeddingGenerator.Generate(query);
        _queryEmbeddingCache[query] = embedding;
        TrimQueryCacheIfNeeded();
        return embedding;
    }

    private void TrimQueryCacheIfNeeded()
    {
        var maxSize = Math.Max(64, _options.QueryEmbeddingCacheSize);
        if (_queryEmbeddingCache.Count <= maxSize)
        {
            return;
        }

        lock (_cacheTrimLock)
        {
            if (_queryEmbeddingCache.Count <= maxSize)
            {
                return;
            }

            var removeCount = _queryEmbeddingCache.Count - maxSize;
            foreach (var key in _queryEmbeddingCache.Keys.Take(removeCount))
            {
                _queryEmbeddingCache.TryRemove(key, out _);
            }
        }
    }

    private static string NormalizeExtension(string extension)
    {
        var trimmed = extension.Trim();

        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        return trimmed.StartsWith(".", StringComparison.Ordinal)
            ? trimmed.ToLowerInvariant()
            : $".{trimmed.ToLowerInvariant()}";
    }
}
