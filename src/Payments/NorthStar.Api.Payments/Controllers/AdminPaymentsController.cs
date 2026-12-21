using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Payments.Contracts;

namespace NorthStar.Api.Payments.Controllers;

[Route("api/admin/payments")]
[Authorize(Policy = AuthPolicies.OrdersRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminPaymentsController(IPaymentsReportingService reporting) : PaymentsControllerBase
{
    [HttpGet("orders/{orderId:guid}")]
    [ProducesResponseType<OrderPaymentLedgerDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOrderLedger(Guid orderId, CancellationToken cancellationToken) =>
        Ok(await reporting.GetOrderLedgerAsync(orderId, cancellationToken));

    [HttpGet("exceptions")]
    [ProducesResponseType<PaymentExceptionsSummaryDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetExceptions([FromQuery] int limit = 50, CancellationToken cancellationToken = default) =>
        Ok(await reporting.GetPaymentExceptionsAsync(limit, cancellationToken));
}
