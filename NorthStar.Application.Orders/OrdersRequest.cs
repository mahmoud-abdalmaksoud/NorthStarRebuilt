using MediatR;

namespace NorthStar.Application.Orders;

public abstract record OrdersRequest<TResponse> : IRequest<Result<TResponse>>, IValidatedRequest
{
    string IValidatedRequest.ValidationErrorCode => "orders.validation";
}
