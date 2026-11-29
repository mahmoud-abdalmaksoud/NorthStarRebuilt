namespace NorthStar.Api.Orders.Contracts;

public sealed record CancelOrderRequest(string Reason);

public sealed record ShipOrderRequest(string? Carrier, string? TrackingNumber);

public sealed record RefundOrderRequest(string Reason);
