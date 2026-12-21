namespace NorthStar.Application.Cart.Commands;

public sealed record CartMutationResult(Guid? CartId, Guid? ItemId);
