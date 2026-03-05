using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NuvaFile.Domain.Entities;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Domain.Models;

namespace NuvaFile.Infrastructure.Persistence;

public class SqliteAssetRepository : IAssetRepository
{
    private const string FtsTableName = "AssetChunksFts";
    private readonly AppDbContext _context;
    private bool _initialized;

    public SqliteAssetRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        CleanupLegacyDatabases();

        await _context.Database.EnsureCreatedAsync(cancellationToken);

        if (await RequiresSchemaResetAsync(cancellationToken))
        {
            await ResetAsync(cancellationToken);
            Console.WriteLine("NuvaFile: banco incompatível detectado, índice resetado para schema v3.");
            return;
        }

        await ApplyPerformancePragmasAsync(cancellationToken);
        await EnsureFtsTableAsync(cancellationToken);
        _initialized = true;
    }

    public async Task<AssetFingerprint?> GetAssetFingerprintAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        return await _context.Assets
            .AsNoTracking()
            .Where(asset => asset.FilePath == filePath)
            .Select(asset => new AssetFingerprint(
                asset.Id,
                asset.Kind,
                asset.FilePath,
                asset.ParentPath,
                asset.DirectoryDepth,
                asset.FileName,
                asset.Extension,
                asset.SizeBytes,
                asset.LastWriteUtc,
                asset.ContentHash))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<List<AssetFingerprint>> GetAllAssetFingerprintsAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);

        return await _context.Assets
            .AsNoTracking()
            .Select(asset => new AssetFingerprint(
                asset.Id,
                asset.Kind,
                asset.FilePath,
                asset.ParentPath,
                asset.DirectoryDepth,
                asset.FileName,
                asset.Extension,
                asset.SizeBytes,
                asset.LastWriteUtc,
                asset.ContentHash))
            .ToListAsync(cancellationToken);
    }

    public async Task UpdateAssetMetadataAsync(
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
        var asset = await _context.Assets.FirstOrDefaultAsync(value => value.Id == assetId, cancellationToken);
        if (asset is null)
        {
            return;
        }

        asset.UpdateMetadata(kind, fileName, parentPath, directoryDepth, extension, sizeBytes, lastWriteUtc, contentHash, indexedAtUtc);
        await _context.SaveChangesAsync(cancellationToken);
        _context.ChangeTracker.Clear();
    }

    public async Task UpsertAssetAsync(
        DigitalAsset asset,
        IReadOnlyList<AssetChunk> chunks,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

        var existing = await _context.Assets
            .FirstOrDefaultAsync(value => value.FilePath == asset.FilePath, cancellationToken);

        Guid assetId;
        string fileName;
        string filePath;
        string parentPath;
        string extension;
        string extractionKind;
        AssetKind kind;

        if (existing is null)
        {
            _context.Assets.Add(asset);
            await _context.SaveChangesAsync(cancellationToken);
            assetId = asset.Id;
            fileName = asset.FileName;
            filePath = asset.FilePath;
            parentPath = asset.ParentPath;
            extension = asset.Extension;
            extractionKind = asset.ExtractionKind;
            kind = asset.Kind;
        }
        else
        {
            existing.UpdateFrom(asset);
            assetId = existing.Id;
            fileName = existing.FileName;
            filePath = existing.FilePath;
            parentPath = existing.ParentPath;
            extension = existing.Extension;
            extractionKind = existing.ExtractionKind;
            kind = existing.Kind;
            await _context.AssetChunks
                .Where(chunk => chunk.AssetId == assetId)
                .ExecuteDeleteAsync(cancellationToken);
            await DeleteFtsByAssetIdAsync(assetId, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
        }

        if (chunks.Count > 0)
        {
            var normalizedChunks = chunks
                .Select(chunk => new AssetChunk(assetId, chunk.ChunkIndex, chunk.Content, chunk.Embedding, chunk.EmbeddingNorm))
                .ToList();

            await _context.AssetChunks.AddRangeAsync(normalizedChunks, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            await InsertFtsRowsAsync(assetId, kind, fileName, filePath, parentPath, extension, extractionKind, normalizedChunks, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        _context.ChangeTracker.Clear();
    }

    public async Task<int> RemoveAssetsNotInAsync(
        IReadOnlyCollection<string> existingPaths,
        CancellationToken cancellationToken = default)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var knownPaths = existingPaths is HashSet<string> set
            ? set
            : new HashSet<string>(existingPaths, comparer);

        var existingAssets = await _context.Assets
            .AsNoTracking()
            .Select(asset => new { asset.Id, asset.FilePath })
            .ToListAsync(cancellationToken);

        var toDelete = existingAssets
            .Where(asset => !knownPaths.Contains(asset.FilePath))
            .ToList();

        if (toDelete.Count == 0)
        {
            return 0;
        }

        foreach (var asset in toDelete)
        {
            await DeleteFtsByAssetIdAsync(asset.Id, cancellationToken);
        }

        var deleted = 0;
        foreach (var batch in toDelete.Chunk(300))
        {
            var batchIds = batch.Select(value => value.Id).ToList();
            deleted += await _context.Assets
                .Where(asset => batchIds.Contains(asset.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        _context.ChangeTracker.Clear();
        return deleted;
    }

    public async Task<List<SearchChunk>> GetAllChunksAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);

        return await _context.AssetChunks
            .AsNoTracking()
            .Include(chunk => chunk.Asset)
            .Select(chunk => new SearchChunk(
                chunk.Id,
                chunk.AssetId,
                chunk.Asset.Kind,
                chunk.Asset.FileName,
                chunk.Asset.FilePath,
                chunk.Asset.ParentPath,
                chunk.Asset.DirectoryDepth,
                chunk.Asset.Extension,
                chunk.Asset.SizeBytes,
                chunk.Asset.LastWriteUtc,
                chunk.Asset.ExtractionKind,
                chunk.Content,
                chunk.Embedding,
                chunk.EmbeddingNorm))
            .ToListAsync(cancellationToken);
    }

    public async Task<List<LexicalChunkHit>> SearchLexicalAsync(
        string query,
        int limit,
        LexicalSearchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
        {
            return [];
        }

        await InitializeAsync(cancellationToken);

        try
        {
            var connection = _context.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
            }

            await using var command = connection.CreateCommand();
            var conditions = new List<string> { $"{FtsTableName} MATCH $query" };

            if (options?.Kind is not null)
            {
                conditions.Add("Kind = $kind");
                var kindParameter = command.CreateParameter();
                kindParameter.ParameterName = "$kind";
                kindParameter.Value = options.Kind.Value == AssetKind.Folder ? "folder" : "file";
                command.Parameters.Add(kindParameter);
            }

            if (!string.IsNullOrWhiteSpace(options?.Extension))
            {
                conditions.Add("Extension = $extension");
                var extensionParameter = command.CreateParameter();
                extensionParameter.ParameterName = "$extension";
                extensionParameter.Value = NormalizeExtension(options.Extension!);
                command.Parameters.Add(extensionParameter);
            }

            if (!string.IsNullOrWhiteSpace(options?.ExtractionKind))
            {
                conditions.Add("ExtractionKind LIKE $extractionKind");
                var extractionParameter = command.CreateParameter();
                extractionParameter.ParameterName = "$extractionKind";
                extractionParameter.Value = $"{options.ExtractionKind!.Trim()}%";
                command.Parameters.Add(extractionParameter);
            }

            if (!string.IsNullOrWhiteSpace(options?.PathContains))
            {
                conditions.Add("FilePath LIKE $pathContains");
                var pathParameter = command.CreateParameter();
                pathParameter.ParameterName = "$pathContains";
                pathParameter.Value = $"%{options.PathContains!.Trim()}%";
                command.Parameters.Add(pathParameter);
            }

            command.CommandText = $"""
                                  SELECT ChunkId, bm25({FtsTableName}) AS Score
                                  FROM {FtsTableName}
                                  WHERE {string.Join(" AND ", conditions)}
                                  ORDER BY Score
                                  LIMIT $limit;
                                  """;

            var queryParameter = command.CreateParameter();
            queryParameter.ParameterName = "$query";
            queryParameter.Value = query;
            command.Parameters.Add(queryParameter);

            var limitParameter = command.CreateParameter();
            limitParameter.ParameterName = "$limit";
            limitParameter.Value = limit;
            command.Parameters.Add(limitParameter);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var result = new List<LexicalChunkHit>();

            while (await reader.ReadAsync(cancellationToken))
            {
                var idText = reader.GetString(0);
                if (!Guid.TryParse(idText, out var chunkId))
                {
                    continue;
                }

                var rawScore = reader.IsDBNull(1) ? 0d : reader.GetDouble(1);
                result.Add(new LexicalChunkHit(chunkId, rawScore));
            }

            return result;
        }
        catch
        {
            return [];
        }
    }

    public async Task<RepositoryStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);

        var assetCount = await _context.Assets.CountAsync(cancellationToken);
        var fileCount = await _context.Assets.CountAsync(value => value.Kind == AssetKind.File, cancellationToken);
        var folderCount = await _context.Assets.CountAsync(value => value.Kind == AssetKind.Folder, cancellationToken);
        var chunkCount = await _context.AssetChunks.CountAsync(cancellationToken);
        var lastIndexedAt = await _context.Assets
            .AsNoTracking()
            .OrderByDescending(asset => asset.IndexedAtUtc)
            .Select(asset => (DateTime?)asset.IndexedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        return new RepositoryStats(assetCount, fileCount, folderCount, chunkCount, lastIndexedAt);
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await _context.Database.EnsureDeletedAsync(cancellationToken);
        await _context.Database.EnsureCreatedAsync(cancellationToken);
        await ApplyPerformancePragmasAsync(cancellationToken);
        await EnsureFtsTableAsync(cancellationToken);
        _context.ChangeTracker.Clear();
        _initialized = true;
    }

    private async Task ApplyPerformancePragmasAsync(CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var pragmas = new[]
        {
            "PRAGMA journal_mode=WAL;",
            "PRAGMA synchronous=NORMAL;",
            "PRAGMA temp_store=MEMORY;",
            "PRAGMA foreign_keys=ON;",
            "PRAGMA cache_size=-64000;"
        };

        foreach (var sql in pragmas)
        {
            await using var command = connection.CreateCommand();
            ApplyCurrentTransaction(command);
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private async Task EnsureFtsTableAsync(CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        ApplyCurrentTransaction(command);
        command.CommandText = $"""
                              CREATE VIRTUAL TABLE IF NOT EXISTS {FtsTableName}
                              USING fts5(
                                  ChunkId UNINDEXED,
                                  AssetId UNINDEXED,
                                  Kind,
                                  Extension,
                                  ExtractionKind,
                                  FileName,
                                  FilePath,
                                  ParentPath,
                                  Content,
                                  tokenize = 'unicode61 remove_diacritics 2'
                              );
                              """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<bool> RequiresSchemaResetAsync(CancellationToken cancellationToken)
    {
        var assetsColumns = await QueryTableColumnsAsync("Assets", cancellationToken);
        var requiredAssetsColumns = new[]
        {
            "Id", "Kind", "FileName", "FilePath", "ParentPath", "DirectoryDepth", "Extension",
            "SizeBytes", "LastWriteUtc", "ContentHash", "Preview", "ExtractionKind", "IndexedAtUtc"
        };

        if (!ContainsAllColumns(assetsColumns, requiredAssetsColumns))
        {
            return true;
        }

        var ftsColumns = await QueryTableColumnsAsync(FtsTableName, cancellationToken);
        if (ftsColumns.Count == 0)
        {
            return false;
        }

        var requiredFtsColumns = new[]
        {
            "ChunkId", "AssetId", "Kind", "Extension", "ExtractionKind", "FileName", "FilePath", "ParentPath", "Content"
        };

        return !ContainsAllColumns(ftsColumns, requiredFtsColumns);
    }

    private async Task<HashSet<string>> QueryTableColumnsAsync(string tableName, CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName});";

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(1))
            {
                columns.Add(reader.GetString(1));
            }
        }

        return columns;
    }

    private static bool ContainsAllColumns(HashSet<string> actualColumns, IReadOnlyList<string> requiredColumns)
    {
        if (actualColumns.Count == 0)
        {
            return false;
        }

        foreach (var column in requiredColumns)
        {
            if (!actualColumns.Contains(column))
            {
                return false;
            }
        }

        return true;
    }

    private async Task DeleteFtsByAssetIdAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        ApplyCurrentTransaction(command);
        command.CommandText = $"DELETE FROM {FtsTableName} WHERE AssetId = $assetId;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$assetId";
        parameter.Value = assetId.ToString();
        command.Parameters.Add(parameter);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task InsertFtsRowsAsync(
        Guid assetId,
        AssetKind kind,
        string fileName,
        string filePath,
        string parentPath,
        string extension,
        string extractionKind,
        IReadOnlyList<AssetChunk> chunks,
        CancellationToken cancellationToken)
    {
        if (chunks.Count == 0)
        {
            return;
        }

        var connection = _context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        ApplyCurrentTransaction(command);
        command.CommandText = $"""
                              INSERT INTO {FtsTableName} (
                                  ChunkId,
                                  AssetId,
                                  Kind,
                                  Extension,
                                  ExtractionKind,
                                  FileName,
                                  FilePath,
                                  ParentPath,
                                  Content)
                              VALUES (
                                  $chunkId,
                                  $assetId,
                                  $kind,
                                  $extension,
                                  $extractionKind,
                                  $fileName,
                                  $filePath,
                                  $parentPath,
                                  $content);
                              """;

        var chunkIdParameter = command.CreateParameter();
        chunkIdParameter.ParameterName = "$chunkId";
        command.Parameters.Add(chunkIdParameter);

        var assetIdParameter = command.CreateParameter();
        assetIdParameter.ParameterName = "$assetId";
        assetIdParameter.Value = assetId.ToString();
        command.Parameters.Add(assetIdParameter);

        var kindParameter = command.CreateParameter();
        kindParameter.ParameterName = "$kind";
        kindParameter.Value = kind == AssetKind.Folder ? "folder" : "file";
        command.Parameters.Add(kindParameter);

        var extensionParameter = command.CreateParameter();
        extensionParameter.ParameterName = "$extension";
        extensionParameter.Value = NormalizeExtension(extension);
        command.Parameters.Add(extensionParameter);

        var extractionKindParameter = command.CreateParameter();
        extractionKindParameter.ParameterName = "$extractionKind";
        extractionKindParameter.Value = extractionKind;
        command.Parameters.Add(extractionKindParameter);

        var fileNameParameter = command.CreateParameter();
        fileNameParameter.ParameterName = "$fileName";
        fileNameParameter.Value = fileName;
        command.Parameters.Add(fileNameParameter);

        var filePathParameter = command.CreateParameter();
        filePathParameter.ParameterName = "$filePath";
        filePathParameter.Value = filePath;
        command.Parameters.Add(filePathParameter);

        var parentPathParameter = command.CreateParameter();
        parentPathParameter.ParameterName = "$parentPath";
        parentPathParameter.Value = parentPath;
        command.Parameters.Add(parentPathParameter);

        var contentParameter = command.CreateParameter();
        contentParameter.ParameterName = "$content";
        command.Parameters.Add(contentParameter);

        foreach (var chunk in chunks)
        {
            chunkIdParameter.Value = chunk.Id.ToString();
            contentParameter.Value = chunk.Content;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static string NormalizeExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return string.Empty;
        }

        var trimmed = extension.Trim();
        return trimmed.StartsWith(".", StringComparison.Ordinal) ? trimmed.ToLowerInvariant() : $".{trimmed.ToLowerInvariant()}";
    }

    private static void CleanupLegacyDatabases()
    {
        foreach (var legacyPath in DatabasePathResolver.GetLegacyDatabasePaths())
        {
            try
            {
                if (File.Exists(legacyPath))
                {
                    File.Delete(legacyPath);
                }
            }
            catch
            {
            }
        }
    }

    private void ApplyCurrentTransaction(IDbCommand command)
    {
        var transaction = _context.Database.CurrentTransaction?.GetDbTransaction();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }
    }
}
