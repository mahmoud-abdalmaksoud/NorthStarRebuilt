using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed class ProductCommandExecutor(
    IProductWriteRepository repository,
    ICatalogUnitOfWork unitOfWork,
    ICatalogCacheInvalidator? cacheInvalidator = null,
    ILogger<ProductCommandExecutor>? logger = null,
    IProductSearchSynchronizer? searchSynchronizer = null)
{
    private readonly ICatalogCacheInvalidator _cacheInvalidator = cacheInvalidator ?? NullCatalogCacheInvalidator.Instance;
    private readonly ILogger<ProductCommandExecutor> _logger = logger ?? NullLogger<ProductCommandExecutor>.Instance;
    private readonly IProductSearchSynchronizer _searchSynchronizer = searchSynchronizer ?? NullProductSearchSynchronizer.Instance;
    public Task<Result<ProductMutationResult>> ApplyAsync(Guid productId, string expectedVersion,
        Func<Product, Result<Guid?>> change, CancellationToken cancellationToken, bool includeDeleted = false,
        string invalidationReason = "ProductUpdated") =>
        ApplyAsync(productId, expectedVersion, (product, _) => Task.FromResult(change(product)), cancellationToken, includeDeleted, invalidationReason);

    public async Task<Result<ProductMutationResult>> CreateAsync(
        Func<CancellationToken, Task<Result<Product>>> create, CancellationToken cancellationToken,
        string invalidationReason = "ProductCreated")
    {
        await unitOfWork.BeginAsync(cancellationToken);
        try
        {
            var result = await create(cancellationToken);
            if (!result.IsSuccess)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                return Result<ProductMutationResult>.Failure(result.Errors);
            }

            repository.Add(result.Value);
            await unitOfWork.CommitAsync(cancellationToken);
            await SyncSearchSafelyAsync(result.Value.Id.Value, invalidationReason, cancellationToken);
            await _cacheInvalidator.InvalidateProductAsync(result.Value.Id.Value, invalidationReason, cancellationToken);
            return Success(result.Value, result.Value.Id.Value);
        }
        catch (CatalogWriteConflictException exception)
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            _logger.LogWarning("Catalog create conflicted with write constraint. ErrorCode={ErrorCode}", exception.Code);
            return Conflict(exception);
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<Result<ProductMutationResult>> ApplyAsync(Guid productId, string expectedVersion,
        Func<Product, CancellationToken, Task<Result<Guid?>>> change, CancellationToken cancellationToken,
        bool includeDeleted = false, string invalidationReason = "ProductUpdated")
    {
        await unitOfWork.BeginAsync(cancellationToken);
        try
        {
            var product = await repository.GetForUpdateAsync(ProductId.From(productId), includeDeleted, cancellationToken);
            if (product is null)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                return Result<ProductMutationResult>.Failure(CatalogErrors.NotFound("Product"));
            }

            var version = Convert.FromBase64String(expectedVersion);
            if (!repository.GetVersion(product).AsSpan().SequenceEqual(version))
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                _logger.LogWarning("Catalog optimistic concurrency mismatch detected. ProductId={ProductId}", productId);
                return Result<ProductMutationResult>.Failure(
                    Error.Conflict("catalog.concurrency", "The product changed. Reload it before submitting another command."));
            }

            repository.SetExpectedVersion(product, version);
            var result = await change(product, cancellationToken);
            if (!result.IsSuccess)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                return Result<ProductMutationResult>.Failure(result.Errors);
            }

            await unitOfWork.CommitAsync(cancellationToken);
            await SyncSearchSafelyAsync(productId, invalidationReason, cancellationToken);
            await _cacheInvalidator.InvalidateProductAsync(productId, invalidationReason, cancellationToken);
            return Success(product, result.Value);
        }
        catch (CatalogWriteConflictException exception)
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            _logger.LogWarning("Catalog update conflicted with write constraint. ProductId={ProductId}, ErrorCode={ErrorCode}",
                productId, exception.Code);
            return Conflict(exception);
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task SyncSearchSafelyAsync(Guid productId, string reason, CancellationToken cancellationToken)
    {
        try
        {
            await _searchSynchronizer.SyncProductAsync(productId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Elasticsearch synchronization failed after SQL commit. ProductId={ProductId}, Reason={Reason}",
                productId, reason);
        }
    }

    private Result<ProductMutationResult> Success(Product product, Guid? resourceId) =>
        Result<ProductMutationResult>.Success(new(product.Id.Value,
            Convert.ToBase64String(repository.GetVersion(product)), resourceId));

    private static Result<ProductMutationResult> Conflict(CatalogWriteConflictException exception) =>
        Result<ProductMutationResult>.Failure(Error.Conflict(exception.Code, exception.Message));
}
