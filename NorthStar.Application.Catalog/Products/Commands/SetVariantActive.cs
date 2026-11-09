using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record SetVariantActive(Guid ProductId, string ExpectedVersion, Guid VariantId, bool IsActive) : ProductCommand(ProductId, ExpectedVersion);

public sealed class SetVariantActiveValidator : ProductCommandValidator<SetVariantActive>
{
    public SetVariantActiveValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
    }
}

public sealed class SetVariantActiveHandler(ProductCommandExecutor executor) : IRequestHandler<SetVariantActive, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(SetVariantActive request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.Variants.Any(item => item.Id.Value == request.VariantId)) return CommandResult.Missing("Variant");
            product.SetVariantActive(ProductVariantId.From(request.VariantId), request.IsActive);
            return CommandResult.Ok(request.VariantId);
        }, cancellationToken);
}
