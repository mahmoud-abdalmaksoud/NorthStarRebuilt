using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record ReindexProductSearch : IRequest<Result<ProductReindexResult>>;

public sealed class ReindexProductSearchHandler(IProductSearchIndexer? indexer = null)
    : IRequestHandler<ReindexProductSearch, Result<ProductReindexResult>>
{
    public async Task<Result<ProductReindexResult>> Handle(
        ReindexProductSearch request,
        CancellationToken cancellationToken)
    {
        if (indexer is null)
        {
            return Result<ProductReindexResult>.Failure(
                Error.Conflict("catalog.search.disabled", "Elasticsearch product search indexing is not configured."));
        }

        var result = await indexer.ReindexAllAsync(cancellationToken);
        return Result<ProductReindexResult>.Success(result);
    }
}
