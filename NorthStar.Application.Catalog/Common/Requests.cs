using MediatR;

namespace NorthStar.Application.Catalog.Common;

public interface ICommand<T> : IRequest<Result<T>>;
public interface IQuery<T> : IRequest<Result<T>>;

public sealed record ProductMutationResult(Guid ProductId, string Version, Guid? ResourceId = null);
