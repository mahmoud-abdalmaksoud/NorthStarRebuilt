using FluentValidation;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public abstract record ProductCommand(Guid ProductId, string ExpectedVersion) : ICommand<ProductMutationResult>;

public abstract class ProductCommandValidator<T> : AbstractValidator<T> where T : ProductCommand
{
    protected ProductCommandValidator()
    {
        RuleFor(command => command.ProductId).NotEmpty();
        RuleFor(command => command.ExpectedVersion).Must(ProductInput.ValidVersion)
            .WithMessage("ExpectedVersion must be a Base64-encoded 8-byte rowversion.");
    }
}

public static class ProductInput
{
    public const decimal MaximumPrice = 9999999999999999.99m;

    public static bool ValidVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        Span<byte> bytes = stackalloc byte[8];
        return Convert.TryFromBase64String(value, bytes, out var length) && length == 8;
    }

    public static bool Name(string? value) => Valid(() => ProductName.From(value!));
    public static bool Description(string? value) => Valid(() => ProductDescription.From(value));
    public static bool Sku(string? value) => Valid(() => ProductSku.From(value!));
    public static bool Size(string? value) => Valid(() => ProductVariantSize.From(value!));
    public static bool Color(string? value) => Valid(() => ProductVariantColor.From(value!));
    public static bool Url(string? value) => Valid(() => ProductImageUrl.From(value!));

    private static bool Valid(Action create)
    {
        try { create(); return true; }
        catch (ArgumentException) { return false; }
    }
}
