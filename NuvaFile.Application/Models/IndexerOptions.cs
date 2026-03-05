namespace NuvaFile.Application.Models;

public sealed class IndexerOptions
{
    public string RootPath { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public IReadOnlyList<string> ExcludeDirectories { get; init; } =
    [
        ".cache",
        ".local/share/Trash",
        ".local/share/nuvafile",
        ".config/google-chrome",
        ".mozilla",
        ".npm",
        ".nuget",
        ".cargo",
        ".steam",
        ".var",
        "AppData/Local/nuvafile",
        "node_modules",
        ".git",
        "bin",
        "obj"
    ];
    public bool IgnoreHidden { get; init; } = true;
    public long MaxExtractBytes { get; init; } = 25L * 1024L * 1024L;
    public string OcrLanguages { get; init; } = "por+eng";
    public TimeSpan PdfTextTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan PdfOcrTimeout { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan ImageOcrTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public int TopK { get; init; } = 20;
    public double MinScore { get; init; } = 0.42;
    public int ChunkSize { get; init; } = 1000;
    public int ChunkOverlap { get; init; } = 150;
    public int ShortContentThreshold { get; init; } = 350;
    public int MaxChunksPerAsset { get; init; } = 12;
    public string EmbeddingProvider { get; init; } = Environment.GetEnvironmentVariable("NUVAFILE_EMBEDDING_PROVIDER") ?? "ollama";
    public string OllamaEndpoint { get; init; } = Environment.GetEnvironmentVariable("NUVAFILE_OLLAMA_ENDPOINT") ?? "http://127.0.0.1:11434";
    public string OllamaModel { get; init; } = Environment.GetEnvironmentVariable("NUVAFILE_OLLAMA_MODEL") ?? "bge-m3";
    public TimeSpan OllamaTimeout { get; init; } = TimeSpan.FromSeconds(45);
    public bool AllowEmbeddingFallback { get; init; } = true;
    public int QueryEmbeddingCacheSize { get; init; } = 512;
}
