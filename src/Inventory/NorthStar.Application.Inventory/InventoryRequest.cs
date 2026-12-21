using MediatR;

namespace NorthStar.Application.Inventory;

public abstract record InventoryRequest<TResponse> : IRequest<Result<TResponse>>, IValidatedRequest
{
    public string ValidationErrorCode => "inventory.validation";
}
