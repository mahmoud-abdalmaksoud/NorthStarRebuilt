using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Common;

public enum ErrorKind { Validation, NotFound, Conflict, Unauthorized, Forbidden, Unavailable }

public sealed record Error(string Code, string Message, ErrorKind Kind, string? Field = null)
{
    public static Error Conflict(string code, string message, string? field = null) => new(code, message, ErrorKind.Conflict, field);
}

public interface IApplicationResult<TSelf> where TSelf : IApplicationResult<TSelf>
{
    bool IsSuccess { get; }
    IReadOnlyList<Error> Errors { get; }
    static abstract TSelf Failure(IReadOnlyList<Error> errors);
}

public interface ICacheableResult<TSelf> : IApplicationResult<TSelf> where TSelf : ICacheableResult<TSelf>
{
    static abstract Task<TSelf> GetOrCreateCachedAsync(
        IApplicationCache cache,
        CacheExecutionContext context,
        Func<CancellationToken, Task<TSelf>> origin,
        CancellationToken cancellationToken);
}

public sealed class Result<T> : ICacheableResult<Result<T>>
{
    private readonly T? _value;

    private Result(T? value, IReadOnlyList<Error> errors)
    {
        _value = value;
        Errors = Array.AsReadOnly(errors.ToArray());
    }

    public bool IsSuccess => Errors.Count == 0;
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("A failed result has no value.");
    public IReadOnlyList<Error> Errors { get; }

    public static Result<T> Success(T value) => new(value, Array.Empty<Error>());
    public static Result<T> Failure(Error error) => Failure(new[] { error });
    public static Result<T> Failure(IReadOnlyList<Error> errors)
    {
        if (errors.Count == 0) throw new ArgumentException("A failure requires at least one error.", nameof(errors));
        return new(default, errors);
    }

    public static Task<Result<T>> GetOrCreateCachedAsync(
        IApplicationCache cache,
        CacheExecutionContext context,
        Func<CancellationToken, Task<Result<T>>> origin,
        CancellationToken cancellationToken) =>
        cache.GetOrCreateResultAsync(context, origin, cancellationToken);
}
