using System.Diagnostics;
using System.Security.Cryptography;
using NuvaFile.Application.Abstractions;
using NuvaFile.Application.Models;
using NuvaFile.Domain.Entities;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Domain.Models;

namespace NuvaFile.Application.Services;

public class FileIndexingService
{
    private static readonly HashSet<string> TextExtensions =
    [
        ".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".ini", ".log",
        ".cs", ".js", ".ts", ".py", ".java", ".go", ".rs", ".cpp", ".h", ".html", ".css",
        ".sql", ".sh"
    ];

    private static readonly HashSet<string> ImageExtensions =
    [
        ".png", ".jpg", ".jpeg", ".webp", ".tif", ".tiff", ".bmp"
    ];

    private static readonly HashSet<string> OfficeExtensions =
    [
        ".docx", ".xlsx", ".pptx"
    ];

    private readonly IAssetRepository _repository;
    private readonly IEmbeddingGenerator _embeddingGenerator;
    private readonly IContentExtractor _contentExtractor;
    private readonly IndexerOptions _options;
    private readonly StringComparer _pathComparer;

    public FileIndexingService(
        IAssetRepository repository,
        IEmbeddingGenerator embeddingGenerator,
        IContentExtractor contentExtractor,
        IndexerOptions options)
    {
        _repository = repository;
        _embeddingGenerator = embeddingGenerator;
        _contentExtractor = contentExtractor;
        _options = options;
        _pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    }

    public async Task<IndexingRunResult> IndexIncrementalAsync(
        IProgress<IndexingProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _repository.InitializeAsync(cancellationToken);

        var stopwatch = Stopwatch.StartNew();
        var processed = 0;
        var added = 0;
        var updated = 0;
        var skipped = 0;
        var errors = 0;
        var scannedPaths = new HashSet<string>(_pathComparer);
        var fingerprints = await LoadFingerprintsByPathAsync(cancellationToken);
        var totalEntries = EnumerateEntries(_options.RootPath).Count();

        progress?.Report(new IndexingProgressUpdate(
            "starting",
            string.Empty,
            processed,
            added,
            updated,
            skipped,
            errors,
            totalEntries));

        foreach (var entry in EnumerateEntries(_options.RootPath))
        {
            cancellationToken.ThrowIfCancellationRequested();

            processed++;
            scannedPaths.Add(entry.Path);
            progress?.Report(new IndexingProgressUpdate(
                "processing",
                entry.Path,
                processed,
                added,
                updated,
                skipped,
                errors,
                totalEntries));

            try
            {
                var wasChanged = entry.Kind == AssetKind.File
                    ? await ProcessFileAsync(entry.Path, fingerprints, cancellationToken)
                    : await ProcessFolderAsync(entry.Path, fingerprints, cancellationToken);

                if (wasChanged is null)
                {
                    skipped++;
                    progress?.Report(new IndexingProgressUpdate(
                        "skipped",
                        entry.Path,
                        processed,
                        added,
                        updated,
                        skipped,
                        errors,
                        totalEntries));
                    continue;
                }

                if (wasChanged.Value)
                {
                    updated++;
                    progress?.Report(new IndexingProgressUpdate(
                        "updated",
                        entry.Path,
                        processed,
                        added,
                        updated,
                        skipped,
                        errors,
                        totalEntries));
                }
                else
                {
                    added++;
                    progress?.Report(new IndexingProgressUpdate(
                        "added",
                        entry.Path,
                        processed,
                        added,
                        updated,
                        skipped,
                        errors,
                        totalEntries));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                errors++;
                progress?.Report(new IndexingProgressUpdate(
                    "error",
                    entry.Path,
                    processed,
                    added,
                    updated,
                    skipped,
                    errors,
                    totalEntries));
            }
        }

        var deleted = await _repository.RemoveAssetsNotInAsync(scannedPaths, cancellationToken);
        stopwatch.Stop();
        progress?.Report(new IndexingProgressUpdate(
            "completed",
            string.Empty,
            processed,
            added,
            updated,
            skipped,
            errors,
            totalEntries));
        return new IndexingRunResult(added, updated, skipped, deleted, errors, stopwatch.Elapsed);
    }

    public async Task<IndexingRunResult> ReindexAsync(
        IProgress<IndexingProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _repository.ResetAsync(cancellationToken);
        return await IndexIncrementalAsync(progress, cancellationToken);
    }

    private async Task<bool?> ProcessFileAsync(
        string filePath,
        Dictionary<string, AssetFingerprint> fingerprints,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        var fileInfo = new FileInfo(filePath);
        fingerprints.TryGetValue(filePath, out var fingerprint);

        if (fingerprint is not null &&
            fingerprint.Kind == AssetKind.File &&
            fingerprint.SizeBytes == fileInfo.Length &&
            fingerprint.LastWriteUtc == fileInfo.LastWriteTimeUtc)
        {
            return null;
        }

        var extension = fileInfo.Extension.ToLowerInvariant();
        var requiresStrongHash = RequiresStrongHash(extension, fileInfo.Length);
        var contentHash = requiresStrongHash
            ? await ComputeFileHashAsync(filePath, cancellationToken)
            : BuildFastMetadataHash(fileInfo.Length, fileInfo.LastWriteTimeUtc);

        var parentPath = Path.GetDirectoryName(filePath) ?? string.Empty;
        var directoryDepth = ComputeDirectoryDepth(parentPath);

        if (fingerprint is not null &&
            fingerprint.Kind == AssetKind.File &&
            fingerprint.ContentHash == contentHash)
        {
            await _repository.UpdateAssetMetadataAsync(
                fingerprint.Id,
                AssetKind.File,
                fileInfo.Name,
                parentPath,
                directoryDepth,
                extension,
                fileInfo.Length,
                fileInfo.LastWriteTimeUtc,
                contentHash,
                DateTime.UtcNow,
                cancellationToken);

            fingerprint = fingerprint with
            {
                ParentPath = parentPath,
                DirectoryDepth = directoryDepth,
                LastWriteUtc = fileInfo.LastWriteTimeUtc,
                ContentHash = contentHash,
                SizeBytes = fileInfo.Length
            };
            fingerprints[filePath] = fingerprint;
            return null;
        }

        var extractionResult = fileInfo.Length > _options.MaxExtractBytes
            ? ExtractionResult.MetadataOnly("metadata_only_size_limit")
            : await _contentExtractor.ExtractAsync(filePath, cancellationToken);

        var searchableText = BuildSearchableText(filePath, extractionResult.Content);
        var chunks = ChunkingService.CreateChunks(
            searchableText,
            _options.ChunkSize,
            _options.ChunkOverlap,
            _options.ShortContentThreshold);
        LimitChunks(chunks);

        if (chunks.Count == 0)
        {
            chunks.Add(ChunkingService.NormalizeWhitespace(BuildMetadataFallback(filePath)));
        }

        var preview = BuildPreview(searchableText);
        var extractionKind = extractionResult.Success
            ? extractionResult.ExtractionKind
            : $"{extractionResult.ExtractionKind}_fallback";

        var asset = new DigitalAsset(
            AssetKind.File,
            fileInfo.Name,
            filePath,
            parentPath,
            directoryDepth,
            extension,
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc,
            contentHash,
            preview,
            extractionKind,
            DateTime.UtcNow);

        var chunkEntities = BuildChunkEntities(asset.Id, chunks, generateEmbeddings: true);
        await _repository.UpsertAssetAsync(asset, chunkEntities, cancellationToken);

        fingerprints[filePath] = new AssetFingerprint(
            asset.Id,
            AssetKind.File,
            filePath,
            parentPath,
            directoryDepth,
            fileInfo.Name,
            extension,
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc,
            contentHash);

        return fingerprint is not null;
    }

    private async Task<bool?> ProcessFolderAsync(
        string folderPath,
        Dictionary<string, AssetFingerprint> fingerprints,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folderPath))
        {
            return null;
        }

        var directoryInfo = new DirectoryInfo(folderPath);
        fingerprints.TryGetValue(folderPath, out var fingerprint);

        var folderHash = BuildFolderHash(directoryInfo);
        var parentPath = directoryInfo.Parent?.FullName ?? string.Empty;
        var directoryDepth = ComputeDirectoryDepth(folderPath);

        if (fingerprint is not null &&
            fingerprint.Kind == AssetKind.Folder &&
            fingerprint.LastWriteUtc == directoryInfo.LastWriteTimeUtc &&
            fingerprint.ContentHash == folderHash)
        {
            return null;
        }

        var searchableText = BuildFolderSearchableText(folderPath);
        var chunks = ChunkingService.CreateChunks(
            searchableText,
            _options.ChunkSize,
            _options.ChunkOverlap,
            _options.ShortContentThreshold);
        LimitChunks(chunks);

        if (chunks.Count == 0)
        {
            chunks.Add(ChunkingService.NormalizeWhitespace(searchableText));
        }

        var asset = new DigitalAsset(
            AssetKind.Folder,
            directoryInfo.Name,
            folderPath,
            parentPath,
            directoryDepth,
            string.Empty,
            0,
            directoryInfo.LastWriteTimeUtc,
            folderHash,
            BuildPreview(searchableText),
            "folder_metadata",
            DateTime.UtcNow);

        var chunkEntities = BuildChunkEntities(asset.Id, chunks, generateEmbeddings: false);
        await _repository.UpsertAssetAsync(asset, chunkEntities, cancellationToken);

        fingerprints[folderPath] = new AssetFingerprint(
            asset.Id,
            AssetKind.Folder,
            folderPath,
            parentPath,
            directoryDepth,
            directoryInfo.Name,
            string.Empty,
            0,
            directoryInfo.LastWriteTimeUtc,
            folderHash);

        return fingerprint is not null;
    }

    private List<AssetChunk> BuildChunkEntities(Guid assetId, IReadOnlyList<string> chunks, bool generateEmbeddings)
    {
        var entities = new List<AssetChunk>(chunks.Count);

        for (var index = 0; index < chunks.Count; index++)
        {
            var embedding = generateEmbeddings
                ? _embeddingGenerator.Generate(chunks[index])
                : Array.Empty<float>();
            var norm = ComputeNorm(embedding);
            entities.Add(new AssetChunk(assetId, index, chunks[index], embedding, norm));
        }

        return entities;
    }

    private static float ComputeNorm(float[] vector)
    {
        var sum = 0d;
        foreach (var value in vector)
        {
            sum += value * value;
        }

        return (float)Math.Sqrt(sum);
    }

    private static async Task<string> ComputeFileHashAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }

    private string BuildSearchableText(string filePath, string extractedContent)
    {
        var preamble = BuildMetadataFallback(filePath);
        if (string.IsNullOrWhiteSpace(extractedContent))
        {
            return preamble;
        }

        return $"{preamble} {extractedContent}";
    }

    private string BuildMetadataFallback(string filePath)
    {
        var relativePath = Path.GetRelativePath(_options.RootPath, filePath);
        var relativeDirectory = Path.GetDirectoryName(relativePath) ?? string.Empty;
        var segments = relativeDirectory
            .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .TakeLast(3);
        var context = string.Join(' ', segments);
        var fileName = Path.GetFileName(filePath);
        return $"{fileName} {context}";
    }

    private string BuildFolderSearchableText(string folderPath)
    {
        var relative = Path.GetRelativePath(_options.RootPath, folderPath)
            .Replace('\\', '/');

        var segments = relative
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .TakeLast(4)
            .ToArray();

        var folderName = Path.GetFileName(folderPath);
        var context = string.Join(' ', segments);
        return $"{folderName} {context} folder diretório pasta";
    }

    private static string BuildFolderHash(DirectoryInfo info)
    {
        return $"DIR:{info.LastWriteTimeUtc.Ticks}:{info.Name}";
    }

    private static string BuildFastMetadataHash(long sizeBytes, DateTime lastWriteUtc)
    {
        return $"META:{sizeBytes}:{lastWriteUtc.Ticks}";
    }

    private bool RequiresStrongHash(string extension, long sizeBytes)
    {
        if (sizeBytes > _options.MaxExtractBytes)
        {
            return false;
        }

        if (extension == ".pdf")
        {
            return true;
        }

        return TextExtensions.Contains(extension) ||
               ImageExtensions.Contains(extension) ||
               OfficeExtensions.Contains(extension);
    }

    private void LimitChunks(List<string> chunks)
    {
        var maxChunks = Math.Max(1, _options.MaxChunksPerAsset);
        if (chunks.Count <= maxChunks)
        {
            return;
        }

        if (maxChunks == 1)
        {
            var first = chunks[0];
            chunks.Clear();
            chunks.Add(first);
            return;
        }

        var reduced = new List<string>(maxChunks);
        var step = (double)(chunks.Count - 1) / (maxChunks - 1);

        for (var index = 0; index < maxChunks; index++)
        {
            var sourceIndex = (int)Math.Round(index * step, MidpointRounding.AwayFromZero);
            sourceIndex = Math.Clamp(sourceIndex, 0, chunks.Count - 1);
            reduced.Add(chunks[sourceIndex]);
        }

        chunks.Clear();
        chunks.AddRange(reduced);
    }

    private static string BuildPreview(string text)
    {
        var normalized = ChunkingService.NormalizeWhitespace(text);
        if (normalized.Length <= 400)
        {
            return normalized;
        }

        return normalized[..400];
    }

    private IEnumerable<IndexEntry> EnumerateEntries(string rootPath)
    {
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            if (!PathEquals(current, rootPath))
            {
                yield return new IndexEntry(AssetKind.Folder, current);
            }

            IEnumerable<string> directories;
            try
            {
                directories = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var directory in directories)
            {
                if (ShouldSkipDirectory(directory, rootPath))
                {
                    continue;
                }

                stack.Push(directory);
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (ShouldSkipFile(file))
                {
                    continue;
                }

                yield return new IndexEntry(AssetKind.File, file);
            }
        }
    }

    private bool ShouldSkipDirectory(string directoryPath, string rootPath)
    {
        var directoryName = Path.GetFileName(directoryPath);

        if (IsReparsePoint(directoryPath))
        {
            return true;
        }

        if (_options.IgnoreHidden && IsHidden(directoryPath, directoryName))
        {
            return true;
        }

        var relative = Path.GetRelativePath(rootPath, directoryPath)
            .Replace('\\', '/')
            .Trim('/');

        foreach (var excluded in _options.ExcludeDirectories)
        {
            var normalized = excluded.Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(normalized))
            {
                continue;
            }

            if (relative.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith($"{normalized}/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private bool ShouldSkipFile(string filePath)
    {
        if (IsReparsePoint(filePath))
        {
            return true;
        }

        if (!_options.IgnoreHidden)
        {
            return false;
        }

        var fileName = Path.GetFileName(filePath);
        return IsHidden(filePath, fileName);
    }

    private static bool IsHidden(string fullPath, string name)
    {
        if (name.StartsWith(".", StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            var attributes = File.GetAttributes(fullPath);
            return attributes.HasFlag(FileAttributes.Hidden);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsReparsePoint(string fullPath)
    {
        try
        {
            var attributes = File.GetAttributes(fullPath);
            return attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    private async Task<Dictionary<string, AssetFingerprint>> LoadFingerprintsByPathAsync(CancellationToken cancellationToken)
    {
        var fingerprints = await _repository.GetAllAssetFingerprintsAsync(cancellationToken);
        var map = new Dictionary<string, AssetFingerprint>(_pathComparer);

        foreach (var fingerprint in fingerprints)
        {
            map[fingerprint.FilePath] = fingerprint;
        }

        return map;
    }

    private int ComputeDirectoryDepth(string path)
    {
        var relativePath = Path.GetRelativePath(_options.RootPath, path)
            .Replace('\\', '/')
            .Trim('/');

        if (string.IsNullOrWhiteSpace(relativePath) || relativePath == ".")
        {
            return 0;
        }

        return relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private bool PathEquals(string left, string right)
    {
        return _pathComparer.Equals(Path.GetFullPath(left), Path.GetFullPath(right));
    }

    private readonly record struct IndexEntry(AssetKind Kind, string Path);
}
