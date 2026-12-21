using MediatR;

namespace NorthStar.Application.Payments;

public abstract record PaymentsRequest<T> : IRequest<Result<T>>, IValidatedRequest
{
    public string ValidationErrorCode => "payments.validation";
}
