using FluentValidation;
using MediatR;

namespace NorthStar.Application.Common;

public interface IValidatedRequest
{
    string ValidationErrorCode { get; }
}

public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IValidatedRequest
    where TResponse : IApplicationResult<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var errors = new List<Error>();
        // Sequential execution also supports validators that share a scoped dependency.
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(request, cancellationToken);
            errors.AddRange(result.Errors.Select(failure =>
                new Error(request.ValidationErrorCode, failure.ErrorMessage, ErrorKind.Validation, failure.PropertyName)));
        }

        return errors.Count > 0 ? TResponse.Failure(errors) : await next(cancellationToken);
    }
}
