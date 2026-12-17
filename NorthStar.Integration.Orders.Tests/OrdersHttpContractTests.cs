using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Api.Orders.Controllers;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;
using NorthStar.Infrastructure.Orders.Payments;
using NorthStar.Persistence.Orders;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Integration.Orders.Tests;

public sealed class OrdersHttpContractFixture : IAsyncLifetime
{
    internal CatalogApiFactory Factory { get; } = new(relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

public sealed class OrdersHttpContractTests(OrdersHttpContractFixture fixture) : IClassFixture<OrdersHttpContractFixture>
{
    [Theory]
    [InlineData("GET", "/api/checkout/summary")]
    [InlineData("POST", "/api/checkout/validate")]
    [InlineData("POST", "/api/checkout/place-order")]
    [InlineData("GET", "/api/orders")]
    [InlineData("GET", "/api/orders/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/orders/11111111-1111-1111-1111-111111111111/cancel")]
    [InlineData("GET", "/api/admin/orders")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/process")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/ship")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/deliver")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/refund")]
    public async Task Protected_checkout_and_order_endpoints_challenge_unauthenticated_requests(string method, string path)
    {
        using var client = fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await client.SendAsync(request);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "http.401");
        Assert.Contains(response.Headers.WwwAuthenticate, value => value.Scheme == "Bearer");
    }

    [Theory]
    [InlineData("GET", "/api/admin/orders")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/process")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/ship")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/deliver")]
    [InlineData("POST", "/api/admin/orders/11111111-1111-1111-1111-111111111111/refund")]
    public async Task Admin_order_endpoints_forbid_customer_tokens(string method, string path)
    {
        using var customer = CreateCustomerClient(fixture.Factory, "customer-1");
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
            request.Content = JsonContent.Create(new { reason = "test" });

        using var response = await customer.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.Forbidden, "http.403");
    }

    [Fact]
    public async Task PlaceOrder_requires_IdempotencyKey_header_and_validates_payload_with_problem_details()
    {
        using var customer = CreateCustomerClient(fixture.Factory, "customer-1");

        using var response = await customer.PostAsJsonAsync("/api/checkout/place-order", new
        {
            shippingAddress = new
            {
                recipientName = "Jane Doe",
                line1 = "123 Nile St",
                city = "Cairo",
                postalCode = "11511",
                country = "Egypt"
            },
            shippingMethodCode = "standard"
        });

        await AssertProblem(response, HttpStatusCode.BadRequest, "orders.validation", "idempotencyKey");
    }

    [Fact]
    public async Task Payment_webhook_rejects_missing_or_invalid_signature_with_401_problem_details()
    {
        using var anonymous = fixture.Factory.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/orders/payments/webhook")
        {
            Content = new StringContent("""{"eventId":"evt-1","eventType":"payment.succeeded","orderId":"11111111-1111-1111-1111-111111111111","paymentIntentId":"pi_1"}""",
                Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PaymentWebhooksController.SignatureHeaderName, "invalid-signature");
        req.Headers.Add(PaymentWebhooksController.TimestampHeaderName, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());

        using var response = await anonymous.SendAsync(req);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "orders.invalid_webhook_signature");
    }

    [Fact]
    public async Task Orders_initialization_is_development_only()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.Main(
        [
            "--environment", "Production",
            "--ConnectionStrings:Catalog", "Server=127.0.0.1,1;Database=InitializationTests;Integrated Security=True;Connect Timeout=1",
            "--initialize-orders"
        ]));
        Assert.Contains("only available in Development", exception.Message);
    }

    [Fact]
    public async Task Checkout_and_order_routes_are_documented_in_openapi_with_bearer_security()
    {
        await using var factory = new CatalogApiFactory(environment: "Development");
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var routes = document.RootElement.GetProperty("paths");

        foreach (var (route, method) in new[]
        {
            ("/api/checkout/summary", "get"),
            ("/api/checkout/validate", "post"),
            ("/api/checkout/place-order", "post"),
            ("/api/orders", "get"),
            ("/api/orders/{orderId}", "get"),
            ("/api/orders/{orderId}/cancel", "post"),
            ("/api/admin/orders", "get")
        })
        {
            var operation = routes.GetProperty(route).GetProperty(method);
            var requirement = Assert.Single(operation.GetProperty("security").EnumerateArray());
            Assert.True(requirement.TryGetProperty("Bearer", out _));
        }

        Assert.True(routes.TryGetProperty("/api/orders/payments/webhook", out _));
    }

    [Fact]
    public async Task Payment_webhook_fails_closed_in_production_when_secret_is_unconfigured()
    {
        // Production factory has no Orders:Payment:WebhookSecret configured; signing with the dev secret must be rejected.
        await using var factory = new CatalogApiFactory(environment: "Production");
        using var anonymous = factory.CreateClient();

        var payload = """{"eventId":"evt-prod-1","eventType":"payment.succeeded","orderId":"11111111-1111-1111-1111-111111111111","paymentIntentId":"pi_1","amount":100,"currency":"USD"}""";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var devSigned = SimulatedPaymentGateway.ComputeSignature(payload, timestamp, PaymentGatewayOptions.DefaultDevWebhookSecret);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/orders/payments/webhook")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PaymentWebhooksController.SignatureHeaderName, devSigned);
        req.Headers.Add(PaymentWebhooksController.TimestampHeaderName, timestamp);

        using var response = await anonymous.SendAsync(req);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "orders.invalid_webhook_signature");
    }

    [Fact]
    public void OrdersDbContext_rejects_OrderItem_modification_and_standalone_deletion()
    {
        var dbOptions = new DbContextOptionsBuilder<OrdersDbContext>()
            .UseSqlServer("Server=unused;Database=OrdersGuardTests;Integrated Security=True;TrustServerCertificate=True")
            .Options;

        using var context = new OrdersDbContext(dbOptions);
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var orderId = OrderId.New();
        var order = Order.Create(
            orderId,
            OrderNumber.Generate(now, orderId.Value),
            CustomerId.From("customer-1"),
            [new OrderItemDraft(ProductSnapshot.Create(Guid.NewGuid(), null, "Coat", "COAT-1"), Money.From(50m, Currency.Usd), 1)],
            Address.Create("Jane Doe", "123 Nile St", "Cairo", "11511", "Egypt"),
            null,
            ShippingSelection.Create("standard", "Standard", Money.From(9.99m, Currency.Usd)),
            Money.Zero(Currency.Usd),
            Money.Zero(Currency.Usd),
            null,
            now);

        context.Attach(order);
        var item = Assert.Single(order.Items);

        // Modifying an OrderItem is rejected before hitting the database
        context.Entry(item).State = EntityState.Modified;
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());

        // Standalone deletion of an OrderItem (while parent Order is Unchanged) is also rejected
        context.Entry(item).State = EntityState.Deleted;
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
    }

    internal static HttpClient CreateCustomerClient(CatalogApiFactory factory, string userId)
    {
        var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue(userId, $"{userId}@example.test", [AuthRoles.Customer]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return client;
    }

    internal static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code, string? field = null)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Contains(errors, err =>
            err.GetProperty("code").GetString() == code &&
            (field is null || err.TryGetProperty("field", out var f) && f.GetString() == field));
    }
}
