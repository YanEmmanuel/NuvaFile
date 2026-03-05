using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NuvaFile.Application.Models;
using NuvaFile.Domain.Interfaces;

namespace NuvaFile.Infrastructure.AI;

public sealed class OpenSourceEmbeddingGenerator : IEmbeddingGenerator, IDisposable
{
    private readonly IndexerOptions _options;
    private readonly LocalEmbeddingGenerator _fallback;
    private readonly HttpClient _httpClient;
    private readonly object _stateLock = new();

    private bool _forceFallback;
    private string _providerState = "local";

    public OpenSourceEmbeddingGenerator(IndexerOptions options)
    {
        _options = options;
        _fallback = new LocalEmbeddingGenerator();
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(options.OllamaEndpoint.TrimEnd('/') + "/"),
            Timeout = options.OllamaTimeout
        };
    }

    public float[] Generate(string text)
    {
        var sanitized = string.IsNullOrWhiteSpace(text) ? " " : text;

        if (_options.EmbeddingProvider.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            SetProviderState("local");
            return _fallback.Generate(sanitized);
        }

        if (_forceFallback && _options.AllowEmbeddingFallback)
        {
            SetProviderState("local-fallback");
            return _fallback.Generate(sanitized);
        }

        try
        {
            var embedding = TryGenerateWithEmbedApi(sanitized) ?? TryGenerateWithEmbeddingsApi(sanitized);
            if (embedding is not null && embedding.Length > 0)
            {
                SetProviderState($"ollama:{_options.OllamaModel}");
                return embedding;
            }
        }
        catch
        {
            if (!_options.AllowEmbeddingFallback)
            {
                throw;
            }
        }

        if (_options.AllowEmbeddingFallback)
        {
            _forceFallback = true;
            SetProviderState("local-fallback");
            return _fallback.Generate(sanitized);
        }

        throw new InvalidOperationException("Embedding generation failed without fallback.");
    }

    public string GetProviderState()
    {
        lock (_stateLock)
        {
            return _providerState;
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _fallback.Dispose();
    }

    private float[]? TryGenerateWithEmbedApi(string text)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/embed");
        var payload = JsonSerializer.Serialize(new
        {
            model = _options.OllamaModel,
            input = text
        });

        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = _httpClient.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var stream = response.Content.ReadAsStream();
        using var document = JsonDocument.Parse(stream);

        if (!document.RootElement.TryGetProperty("embeddings", out var embeddingsElement))
        {
            return null;
        }

        if (embeddingsElement.ValueKind != JsonValueKind.Array || embeddingsElement.GetArrayLength() == 0)
        {
            return null;
        }

        var firstEmbedding = embeddingsElement[0];
        return ParseEmbedding(firstEmbedding);
    }

    private float[]? TryGenerateWithEmbeddingsApi(string text)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/embeddings");
        var payload = JsonSerializer.Serialize(new
        {
            model = _options.OllamaModel,
            prompt = text
        });

        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = _httpClient.Send(request);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var stream = response.Content.ReadAsStream();
        using var document = JsonDocument.Parse(stream);

        if (!document.RootElement.TryGetProperty("embedding", out var embeddingElement))
        {
            return null;
        }

        return ParseEmbedding(embeddingElement);
    }

    private static float[]? ParseEmbedding(JsonElement embeddingElement)
    {
        if (embeddingElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = new List<float>();
        foreach (var value in embeddingElement.EnumerateArray())
        {
            if (value.ValueKind == JsonValueKind.Number)
            {
                values.Add(value.GetSingle());
            }
        }

        return values.Count == 0 ? null : values.ToArray();
    }

    private void SetProviderState(string value)
    {
        lock (_stateLock)
        {
            _providerState = value;
        }
    }
}
