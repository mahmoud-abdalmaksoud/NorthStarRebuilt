namespace NorthStar.Application.Catalog.Common;

public enum ErrorKind { Validation, NotFound, Conflict }

public sealed record Error(string Code, string Message, ErrorKind Kind, string? Field = null)
{
    public static Error NotFound(string resource) => new("catalog.not_found", $"{resource} was not found.", ErrorKind.NotFound);
    public static Error Conflict(string code, string message, string? field = null) => new(code, message, ErrorKind.Conflict, field);
}

public interface IApplicationResult<TSelf> where TSelf : IApplicationResult<TSelf>
{
    bool IsSuccess { get; }
    IReadOnlyList<Error> Errors { get; }
    static abstract TSelf Failure(IReadOnlyList<Error> errors);
}

public sealed class Result<T> : IApplicationResult<Result<T>>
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
}
