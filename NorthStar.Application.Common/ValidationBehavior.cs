using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NorthStar.Application.Common;

public interface IValidatedRequest
{
    string ValidationErrorCode { get; }
}

public sealed class ValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators,
    ILogger<ValidationBehavior<TRequest, TResponse>>? logger = null)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IValidatedRequest
    where TResponse : IApplicationResult<TResponse>
{
    private readonly ILogger<ValidationBehavior<TRequest, TResponse>> _logger =
        logger ?? NullLogger<ValidationBehavior<TRequest, TResponse>>.Instance;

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

        if (errors.Count > 0)
        {
            var failedFields = errors
                .Select(e => e.Field)
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            _logger.LogDebug(
                "Validation failed for {RequestName} with {ErrorCode} ({ErrorCount} errors on {FailedFields}).",
                typeof(TRequest).Name,
                request.ValidationErrorCode,
                errors.Count,
                failedFields);

            return TResponse.Failure(errors);
        }

        return await next(cancellationToken);
    }
}
