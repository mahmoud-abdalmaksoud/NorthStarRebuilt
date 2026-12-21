using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record CreateBrand(string Name) : ICommand<BrandLookupDto>;
public sealed record CreateCategory(string Name) : ICommand<CategoryLookupDto>;

public sealed class CreateBrandValidator : AbstractValidator<CreateBrand>
{
    public CreateBrandValidator() => RuleFor(command => command.Name)
        .NotEmpty().Must(name => name is not null && name.Trim().Length <= BrandName.MaxLength);
}

public sealed class CreateCategoryValidator : AbstractValidator<CreateCategory>
{
    public CreateCategoryValidator() => RuleFor(command => command.Name)
        .NotEmpty().Must(name => name is not null && name.Trim().Length <= CategoryName.MaxLength);
}

public sealed class CatalogLookupCommandExecutor(ICatalogUnitOfWork unitOfWork)
{
    public async Task<Result<T>> CreateAsync<T>(Func<T> create, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        try
        {
            var value = create();
            await unitOfWork.CommitAsync(cancellationToken);
            return Result<T>.Success(value);
        }
        catch (CatalogWriteConflictException exception)
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            return Result<T>.Failure(Error.Conflict(exception.Code, exception.Message));
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}

public sealed class CreateBrandHandler(
    IProductWriteRepository repository,
    CatalogLookupCommandExecutor executor,
    ICatalogCacheInvalidator? cacheInvalidator = null,
    ILogger<CreateBrandHandler>? logger = null)
    : IRequestHandler<CreateBrand, Result<BrandLookupDto>>
{
    private readonly ICatalogCacheInvalidator _cacheInvalidator = cacheInvalidator ?? NullCatalogCacheInvalidator.Instance;
    private readonly ILogger<CreateBrandHandler> _logger = logger ?? NullLogger<CreateBrandHandler>.Instance;

    public async Task<Result<BrandLookupDto>> Handle(CreateBrand request, CancellationToken cancellationToken)
    {
        var result = await executor.CreateAsync(() =>
        {
            var brand = Brand.Create(BrandId.New(), BrandName.From(request.Name));
            repository.Add(brand);
            return new BrandLookupDto(brand.Id.Value, brand.Name.Value);
        }, cancellationToken);

        if (result.IsSuccess)
        {
            await _cacheInvalidator.InvalidateBrandsAsync("BrandCreated", cancellationToken);
            _logger.LogInformation("Brand created. BrandId={BrandId}, BrandName={BrandName}", result.Value.Id, result.Value.Name);
        }
        else
        {
            _logger.LogWarning("Brand creation failed. BrandName={BrandName}, ErrorCodes={ErrorCodes}",
                request.Name, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

public sealed class CreateCategoryHandler(
    IProductWriteRepository repository,
    CatalogLookupCommandExecutor executor,
    ICatalogCacheInvalidator? cacheInvalidator = null,
    ILogger<CreateCategoryHandler>? logger = null)
    : IRequestHandler<CreateCategory, Result<CategoryLookupDto>>
{
    private readonly ICatalogCacheInvalidator _cacheInvalidator = cacheInvalidator ?? NullCatalogCacheInvalidator.Instance;
    private readonly ILogger<CreateCategoryHandler> _logger = logger ?? NullLogger<CreateCategoryHandler>.Instance;

    public async Task<Result<CategoryLookupDto>> Handle(CreateCategory request, CancellationToken cancellationToken)
    {
        var result = await executor.CreateAsync(() =>
        {
            var category = Category.Create(CategoryId.New(), CategoryName.From(request.Name));
            repository.Add(category);
            return new CategoryLookupDto(category.Id.Value, category.Name.Value, null);
        }, cancellationToken);

        if (result.IsSuccess)
        {
            await _cacheInvalidator.InvalidateCategoriesAsync("CategoryCreated", cancellationToken);
            _logger.LogInformation("Category created. CategoryId={CategoryId}, CategoryName={CategoryName}", result.Value.Id, result.Value.Name);
        }
        else
        {
            _logger.LogWarning("Category creation failed. CategoryName={CategoryName}, ErrorCodes={ErrorCodes}",
                request.Name, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
