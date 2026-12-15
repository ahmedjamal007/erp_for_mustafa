namespace MedicalTrading.Contracts.Common;

/// <summary>Standard paging/sorting/search input for list endpoints (grids).</summary>
public record PagedRequest
{
    public const int MaxPageSize = 500;

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public string? Search { get; init; }
    public string? SortBy { get; init; }
    public bool SortDescending { get; init; }

    public int Skip => (Math.Max(Page, 1) - 1) * Take;
    public int Take => Math.Clamp(PageSize, 1, MaxPageSize);
}
