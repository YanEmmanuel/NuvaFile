using System.Text.RegularExpressions;

namespace NuvaFile.Application.Services;

public static class ChunkingService
{
    public static List<string> CreateChunks(string text, int chunkSize, int overlap, int shortContentThreshold)
    {
        var normalized = NormalizeWhitespace(text);
        var chunks = new List<string>();

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return chunks;
        }

        if (normalized.Length < shortContentThreshold)
        {
            chunks.Add(normalized);
            return chunks;
        }

        var start = 0;
        while (start < normalized.Length)
        {
            var length = Math.Min(chunkSize, normalized.Length - start);
            chunks.Add(normalized.Substring(start, length));

            if (start + length >= normalized.Length)
            {
                break;
            }

            start += Math.Max(1, chunkSize - overlap);
        }

        return chunks;
    }

    public static string NormalizeWhitespace(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var compact = Regex.Replace(input, "\\s+", " ");
        return compact.Trim();
    }
}
