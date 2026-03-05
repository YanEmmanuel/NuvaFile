namespace NuvaFile.Domain.Entities;

public class DigitalAsset
{
    public DigitalAsset(
        AssetKind kind,
        string fileName,
        string filePath,
        string parentPath,
        int directoryDepth,
        string extension,
        long sizeBytes,
        DateTime lastWriteUtc,
        string contentHash,
        string preview,
        string extractionKind,
        DateTime indexedAtUtc)
    {
        Id = Guid.NewGuid();
        Kind = kind;
        FileName = fileName;
        FilePath = filePath;
        ParentPath = parentPath;
        DirectoryDepth = directoryDepth;
        Extension = extension;
        SizeBytes = sizeBytes;
        LastWriteUtc = lastWriteUtc;
        ContentHash = contentHash;
        Preview = preview;
        ExtractionKind = extractionKind;
        IndexedAtUtc = indexedAtUtc;
    }

    private DigitalAsset()
    {
        ParentPath = string.Empty;
        FileName = string.Empty;
        FilePath = string.Empty;
        Extension = string.Empty;
        ContentHash = string.Empty;
        Preview = string.Empty;
        ExtractionKind = string.Empty;
    }

    public Guid Id { get; private set; }
    public AssetKind Kind { get; private set; }
    public string FileName { get; private set; }
    public string FilePath { get; private set; }
    public string ParentPath { get; private set; }
    public int DirectoryDepth { get; private set; }
    public string Extension { get; private set; }
    public long SizeBytes { get; private set; }
    public DateTime LastWriteUtc { get; private set; }
    public string ContentHash { get; private set; }
    public string Preview { get; private set; }
    public string ExtractionKind { get; private set; }
    public DateTime IndexedAtUtc { get; private set; }
    public ICollection<AssetChunk> Chunks { get; private set; } = new List<AssetChunk>();

    public void UpdateFrom(DigitalAsset source)
    {
        Kind = source.Kind;
        FileName = source.FileName;
        FilePath = source.FilePath;
        ParentPath = source.ParentPath;
        DirectoryDepth = source.DirectoryDepth;
        Extension = source.Extension;
        SizeBytes = source.SizeBytes;
        LastWriteUtc = source.LastWriteUtc;
        ContentHash = source.ContentHash;
        Preview = source.Preview;
        ExtractionKind = source.ExtractionKind;
        IndexedAtUtc = source.IndexedAtUtc;
    }

    public void UpdateMetadata(
        AssetKind kind,
        string fileName,
        string parentPath,
        int directoryDepth,
        string extension,
        long sizeBytes,
        DateTime lastWriteUtc,
        string contentHash,
        DateTime indexedAtUtc)
    {
        Kind = kind;
        FileName = fileName;
        ParentPath = parentPath;
        DirectoryDepth = directoryDepth;
        Extension = extension;
        SizeBytes = sizeBytes;
        LastWriteUtc = lastWriteUtc;
        ContentHash = contentHash;
        IndexedAtUtc = indexedAtUtc;
    }
}
