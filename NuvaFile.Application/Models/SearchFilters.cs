using NuvaFile.Domain.Entities;

namespace NuvaFile.Application.Models;

public sealed record SearchFilters(
    AssetKind? Kind = null,
    string? Extension = null,
    string? PathContains = null,
    DateTime? ModifiedFromUtc = null,
    DateTime? ModifiedToUtc = null,
    long? SizeMinBytes = null,
    long? SizeMaxBytes = null,
    string? SourceKind = null);
