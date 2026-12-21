namespace NorthStar.Application.Catalog.Contracts;

public interface ICartProductCatalog
{
    Task<IReadOnlyDictionary<Guid, CartProduct>> GetProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);
}

public sealed record CartProduct(Guid Id, string Name, string? ImageUrl, bool IsActive,
    IReadOnlyList<CartProductOffer> Offers);

// Null variant identifies a product sold directly. Null stock indicates that Catalog
// does not track stock for that offer. Inactive offers remain visible to existing carts.
public sealed record CartProductOffer(Guid? VariantId, decimal UnitPrice, bool IsActive, int? StockQuantity,
    string? VariantSize = null, string? VariantColor = null)
{
    public bool IsAvailable(int quantity) => IsActive && (StockQuantity is null || StockQuantity >= quantity);
}
