using FluentValidation;
using MediatR;

namespace NorthStar.Application.Cart;

public abstract record CartRequest<TResponse>(string UserId) : IRequest<Result<TResponse>>, IValidatedRequest
{
    string IValidatedRequest.ValidationErrorCode => "cart.validation";
}

public abstract class CartRequestValidator<TRequest, TResponse> : AbstractValidator<TRequest>
    where TRequest : CartRequest<TResponse>
{
    protected CartRequestValidator() => RuleFor(request => request.UserId)
        .NotEmpty().MaximumLength(128).Must(userId => userId is null || userId == userId.Trim())
        .WithMessage("The user ID must have no surrounding whitespace.");
}
