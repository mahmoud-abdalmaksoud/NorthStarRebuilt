using FluentValidation;
using MediatR;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Application.Wishlist;

public abstract record WishlistRequest<TResponse>(string CustomerId) : IRequest<Result<TResponse>>, IValidatedRequest
{
    string IValidatedRequest.ValidationErrorCode => "wishlist.validation";
}

public abstract class WishlistRequestValidator<TRequest, TResponse> : AbstractValidator<TRequest>
    where TRequest : WishlistRequest<TResponse>
{
    protected WishlistRequestValidator() => RuleFor(request => request.CustomerId)
        .NotEmpty().MaximumLength(SavedWishlist.CustomerIdMaxLength)
        .Must(customerId => customerId is null || customerId == customerId.Trim())
        .WithMessage("The customer ID must have no surrounding whitespace.");
}
