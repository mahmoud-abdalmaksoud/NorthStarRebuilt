using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed class ProductCommandExecutor(
    IProductWriteRepository repository,
    ICatalogUnitOfWork unitOfWork,
    ILogger<ProductCommandExecutor>? logger = null)
{
    private readonly ILogger<ProductCommandExecutor> _logger = logger ?? NullLogger<ProductCommandExecutor>.Instance;
    public Task<Result<ProductMutationResult>> ApplyAsync(Guid productId, string expectedVersion,
        Func<Product, Result<Guid?>> change, CancellationToken cancellationToken, bool includeDeleted = false) =>
        ApplyAsync(productId, expectedVersion, (product, _) => Task.FromResult(change(product)), cancellationToken, includeDeleted);

    public async Task<Result<ProductMutationResult>> CreateAsync(
        Func<CancellationToken, Task<Result<Product>>> create, CancellationToken cancellationToken)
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
        bool includeDeleted = false)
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

    private Result<ProductMutationResult> Success(Product product, Guid? resourceId) =>
        Result<ProductMutationResult>.Success(new(product.Id.Value,
            Convert.ToBase64String(repository.GetVersion(product)), resourceId));

    private static Result<ProductMutationResult> Conflict(CatalogWriteConflictException exception) =>
        Result<ProductMutationResult>.Failure(Error.Conflict(exception.Code, exception.Message));
}
