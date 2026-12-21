using MediatR;

namespace NorthStar.Application.Catalog.Contracts;

public sealed record ProductDeactivatedIntegrationEvent(Guid ProductId, DateTime OccurredAt) : INotification;

public sealed record ProductSoftDeletedIntegrationEvent(Guid ProductId, DateTime OccurredAt) : INotification;

public sealed record ProductVariantRemovedIntegrationEvent(Guid ProductId, Guid VariantId, DateTime OccurredAt) : INotification;
