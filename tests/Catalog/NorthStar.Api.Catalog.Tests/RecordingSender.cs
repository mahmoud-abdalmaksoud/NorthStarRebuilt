using MediatR;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Api.Catalog.Tests;

internal sealed class RecordingSender : ISender
{
    internal static readonly Guid ProductId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal const string Version = "AAAAAAAAAAE=";
    internal object? LastRequest { get; private set; }
    internal CancellationToken LastCancellation { get; private set; }
    internal Func<object, CancellationToken, Task<object>>? Handler { get; set; }

    internal void Reset(Func<object, CancellationToken, Task<object>>? handler = null)
    {
        LastRequest = null;
        LastCancellation = default;
        Handler = handler;
    }

    public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        LastCancellation = cancellationToken;
        if (Handler is not null) return (TResponse)await Handler(request, cancellationToken);
        object response = request switch
        {
            GetCurrentUserQuery profile => Result<AuthUser>.Success(new(profile.UserId, "user@example.test", [AuthRoles.Customer])),
            BrowseProducts or ListAdminProducts or ListDeletedProducts =>
                Result<PagedResult<ProductSummaryDto>>.Success(new([], 1, 20, 0)),
            GetProduct or GetAdminProduct or GetDeletedProduct =>
                Result<ProductDetailsDto>.Success(new(ProductId, "Jacket", "", "JACKET", 100, null, true, false, 0, 0,
                    Version, null, null, null, null, DateTime.UtcNow, null, null, [], [])),
            ListProductReviews or ListAdminProductReviews or ListDeletedProductReviews =>
                Result<ProductReviewsDto>.Success(new(ProductId, Version, new([], 1, 20, 0))),
            ListBrands => Result<IReadOnlyList<BrandLookupDto>>.Success([]),
            ListCategories => Result<IReadOnlyList<CategoryLookupDto>>.Success([]),
            _ => Result<ProductMutationResult>.Success(new(ProductId, Version))
        };
        return (TResponse)response;
    }

    public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
        throw new NotSupportedException();
    public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
