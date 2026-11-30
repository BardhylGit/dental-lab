using FluentValidation;

namespace DentalLab.Application.Common;

/// <summary>
/// Server-side pagination parameters for list endpoints, bound from the query string
/// (<c>?page=2&amp;pageSize=50</c>). Pages are 1-based.
/// </summary>
/// <remarks>
/// Bind it with <c>[FromQuery] PageRequest paging</c>. Don't name the parameter <c>page</c> or
/// <c>pageSize</c>: model binding would treat that query key as the object's prefix.
/// </remarks>
public sealed record PageRequest
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxPage = 1_000_000;

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = DefaultPageSize;

    /// <summary>Number of items to skip for this page.</summary>
    public int Skip => (Page - 1) * PageSize;
}

/// <summary>One page of results plus the totals the client needs to page through them.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

/// <summary>Keeps pages within sane bounds so queries can't request unbounded result sets.</summary>
public sealed class PageRequestValidator : AbstractValidator<PageRequest>
{
    public PageRequestValidator()
    {
        RuleFor(request => request.Page).InclusiveBetween(1, PageRequest.MaxPage);
        RuleFor(request => request.PageSize).InclusiveBetween(1, PageRequest.MaxPageSize);
    }
}
