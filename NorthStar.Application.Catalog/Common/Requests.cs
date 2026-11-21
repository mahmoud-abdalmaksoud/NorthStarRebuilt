using MediatR;

namespace NorthStar.Application.Catalog.Common;

public interface ICommand<T> : IRequest<Result<T>>, ICatalogRequest;
public interface IQuery<T> : IRequest<Result<T>>, ICatalogRequest;

public interface ICatalogRequest : IValidatedRequest
{
    string IValidatedRequest.ValidationErrorCode => "catalog.validation";
}

public sealed record ProductMutationResult(Guid ProductId, string Version, Guid? ResourceId = null);
