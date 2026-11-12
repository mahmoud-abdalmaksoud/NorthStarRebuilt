using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Abstractions;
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

public sealed class CreateBrandHandler(IProductWriteRepository repository, CatalogLookupCommandExecutor executor)
    : IRequestHandler<CreateBrand, Result<BrandLookupDto>>
{
    public Task<Result<BrandLookupDto>> Handle(CreateBrand request, CancellationToken cancellationToken) =>
        executor.CreateAsync(() =>
        {
            var brand = Brand.Create(BrandId.New(), BrandName.From(request.Name));
            repository.Add(brand);
            return new BrandLookupDto(brand.Id.Value, brand.Name.Value);
        }, cancellationToken);
}

public sealed class CreateCategoryHandler(IProductWriteRepository repository, CatalogLookupCommandExecutor executor)
    : IRequestHandler<CreateCategory, Result<CategoryLookupDto>>
{
    public Task<Result<CategoryLookupDto>> Handle(CreateCategory request, CancellationToken cancellationToken) =>
        executor.CreateAsync(() =>
        {
            var category = Category.Create(CategoryId.New(), CategoryName.From(request.Name));
            repository.Add(category);
            return new CategoryLookupDto(category.Id.Value, category.Name.Value, null);
        }, cancellationToken);
}
