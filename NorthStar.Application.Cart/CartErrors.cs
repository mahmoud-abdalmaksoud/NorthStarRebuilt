namespace NorthStar.Application.Cart;

internal static class CartErrors
{
    internal static readonly Error ProductNotFound = new("cart.product_not_found",
        "The product was not found.", ErrorKind.NotFound, "productId");

    internal static readonly Error VariantNotFound = new("cart.variant_not_found",
        "The variant was not found for this product.", ErrorKind.NotFound, "variantId");

    internal static readonly Error ItemNotFound = new("cart.item_not_found",
        "The cart item was not found.", ErrorKind.NotFound, "itemId");

    internal static readonly Error ProductUnavailable = Error.Conflict("cart.product_unavailable",
        "The product is unavailable for purchase.");

    internal static readonly Error VariantRequired = new("cart.variant_required",
        "Select a variant for this product.", ErrorKind.Validation, "variantId");

    internal static readonly Error VariantConflict = Error.Conflict("cart.variant_conflict",
        "The cart already contains this product with another variant.", "variantId");

    internal static readonly Error QuantityUnavailable = Error.Conflict("cart.quantity_unavailable",
        "The requested quantity exceeds the available quantity.", "quantity");

    internal static readonly Error Concurrency = Error.Conflict("cart.concurrency",
        "The cart changed. Reload it before submitting another change.");

    internal static Error CapacityReached(int maxItems) => Error.Conflict("cart.capacity_reached",
        $"A shopping cart cannot contain more than {maxItems} distinct items.");
}
