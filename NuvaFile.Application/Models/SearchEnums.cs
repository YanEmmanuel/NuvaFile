namespace NuvaFile.Application.Models;

public enum SearchSortMode
{
    Relevance = 0,
    LastWriteDesc = 1
}

public enum SearchMode
{
    Hybrid = 0,
    Lexical = 1,
    Semantic = 2
}
