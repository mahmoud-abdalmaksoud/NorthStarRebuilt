using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;
using Xunit;

namespace NorthStar.Application.Catalog.Tests;

public sealed class QueryTests
{
    [Theory]
    [InlineData(ProductReadScope.Browse)]
    [InlineData(ProductReadScope.Admin)]
    [InlineData(ProductReadScope.Deleted)]
    public async Task Separate_list_contracts_select_the_correct_visibility_scope(ProductReadScope scope)
    {
        using var app = new ApplicationHarness();
        IRequest<Result<PagedResult<ProductSummaryDto>>> request = scope switch
        {
            ProductReadScope.Browse => new BrowseProducts(new()),
            ProductReadScope.Admin => new ListAdminProducts(new()),
            _ => new ListDeletedProducts(new())
        };

        var result = await app.Sender.Send(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(scope, app.Reader.LastScope);
        Assert.Equal(0, app.Store.BeginCalls);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 20)]
    public async Task Invalid_paging_is_rejected_before_query_execution(int page, int pageSize)
    {
        using var app = new ApplicationHarness();
        var result = await app.Sender.Send(new BrowseProducts(new(page, pageSize)));
        Assert.False(result.IsSuccess);
        Assert.Equal(0, app.Reader.ListCalls);
    }

    [Fact]
    public async Task Missing_detail_is_a_structured_not_found_result()
    {
        using var app = new ApplicationHarness();
        var result = await app.Sender.Send(new GetProduct(Guid.NewGuid()));
        Assert.Equal(ErrorKind.NotFound, Assert.Single(result.Errors).Kind);
        Assert.Equal(ProductReadScope.Browse, app.Reader.LastScope);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(null, -5)]
    [InlineData(500, 200)]
    public async Task Invalid_price_filter_bounds_are_rejected_before_query_execution(int? minPrice, int? maxPrice)
    {
        using var app = new ApplicationHarness();
        var search = new ProductSearch(
            MinPrice: minPrice.HasValue ? (decimal)minPrice.Value : null,
            MaxPrice: maxPrice.HasValue ? (decimal)maxPrice.Value : null);
        var result = await app.Sender.Send(new BrowseProducts(search));
        Assert.False(result.IsSuccess);
        Assert.Equal(0, app.Reader.ListCalls);
    }
}
