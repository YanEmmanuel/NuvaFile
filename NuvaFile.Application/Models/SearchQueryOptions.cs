namespace NuvaFile.Application.Models;

public sealed record SearchQueryOptions(
    string Query,
    SearchSortMode SortMode = SearchSortMode.Relevance,
    SearchMode SearchMode = SearchMode.Hybrid,
    double? ScoreMin = null,
    SearchFilters? Filters = null);
