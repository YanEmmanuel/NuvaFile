using NuvaFile.Domain.Entities;

namespace NuvaFile.Domain.Models;

public sealed record LexicalSearchOptions(
    AssetKind? Kind,
    string? Extension,
    string? ExtractionKind,
    string? PathContains);
