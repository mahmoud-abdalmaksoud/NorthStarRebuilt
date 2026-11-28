using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RemoveVariant(Guid ProductId, string ExpectedVersion, Guid VariantId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RemoveVariantValidator : ProductCommandValidator<RemoveVariant>
{
    public RemoveVariantValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
    }
}

public sealed class RemoveVariantHandler(ProductCommandExecutor executor, IPublisher publisher) : IRequestHandler<RemoveVariant, Result<ProductMutationResult>>
{
    public async Task<Result<ProductMutationResult>> Handle(RemoveVariant request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            return product.RemoveVariant(ProductVariantId.From(request.VariantId))
                ? CommandResult.Ok(request.VariantId) : CommandResult.Missing("Variant");
        }, cancellationToken);

        if (result.IsSuccess)
            await publisher.Publish(new ProductVariantRemovedIntegrationEvent(request.ProductId, request.VariantId, DateTime.UtcNow), cancellationToken);

        return result;
    }
}
