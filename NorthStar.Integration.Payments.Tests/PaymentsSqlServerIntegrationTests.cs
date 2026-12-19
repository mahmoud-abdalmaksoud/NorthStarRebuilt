using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Payments.Controllers;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Commands;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Application.Payments.Queries;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Payments;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Orders;
using NorthStar.Persistence.Payments;
using NorthStarRebuilt;
using Xunit;
using PaymentLifecycleStatus = NorthStar.Domain.Payments.Enums.PaymentStatus;

namespace NorthStar.Integration.Payments.Tests;

public sealed class PaymentsSqlServerFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private PaymentsApiFactory? _factory;
    private bool _schemaMigrated;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal PaymentsApiFactory Factory =>
        _factory ?? throw new InvalidOperationException("Payments API factory is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        _factory = new PaymentsApiFactory(_database.ConnectionString, environment: "Development", relaxRateLimiting: true);
        await EnsureAllMigratedAsync();
    }

    private async Task EnsureAllMigratedAsync()
    {
        if (_schemaMigrated)
            return;

        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CartDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
        _schemaMigrated = true;
    }

    internal async Task<SqlServerTestDatabase> ResetToEmptySchemaAsync()
    {
        await Database.ResetSchemaAsync();
        _schemaMigrated = false;
        return Database;
    }

    internal async Task<PaymentsApiFactory> ResetAndGetFactoryAsync()
    {
        await EnsureAllMigratedAsync();
        await Database.ResetDataAsync();
        Factory.StubGateway?.ResetCounters();
        if (Factory.Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
            memoryCache.Clear();
        return Factory;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

public sealed class PaymentsSqlServerIntegrationTests(PaymentsSqlServerFixture shared) : IClassFixture<PaymentsSqlServerFixture>
{
    private const string ProductsAdminPath = "/api/catalog/admin/products";
    private const string WarehousesPath = "/api/warehouses";
    private const string InventoryPath = "/api/inventory";
    private const string CartItemsPath = "/api/cart/items";

    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [SqlServerFact]
    public async Task Development_initialization_and_migration_are_repeatable_and_reversible()
    {
        var database = await shared.ResetToEmptySchemaAsync();
        await Program.Main(
        [
            "--environment", "Development",
            "--ConnectionStrings:Catalog", database.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--initialize-payments"
        ]);

        await using var services = new ServiceCollection()
            .AddLogging()
            .AddPaymentsInfrastructure(database.ConnectionString)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();

        Assert.Equal(payments.Database.GetMigrations(), await payments.Database.GetAppliedMigrationsAsync());
        Assert.False(payments.Database.HasPendingModelChanges());

        // Repeatable migrate
        await payments.Database.MigrateAsync();

        // Reversible migrate
        await payments.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        Assert.Empty(await payments.Database.GetAppliedMigrationsAsync());

        // Re-apply cleanly
        await payments.Database.MigrateAsync();
        Assert.Empty(await payments.Payments.ToListAsync());
    }

    [SqlServerFact]
    public async Task End_to_end_stripe_checkout_webhook_fulfillment_idempotency_and_refund()
    {
        var factory = await shared.ResetAndGetFactoryAsync();

        using var admin = factory.CreateAdminClient();
        using var customer1 = factory.CreateCustomerClient("customer-1");
        using var customer2 = factory.CreateCustomerClient("customer-2");
        using var anonymous = factory.CreateClient();

        // 1. Seed Warehouse + Product + Variant + Inventory (10 units) + Cart (2 units)
        var (productId, variantId) = await SeedInventoryProductAsync(admin, price: 80.00m, initialStock: 10);
        Assert.Equal(HttpStatusCode.OK,
            (await customer1.PostAsJsonAsync(CartItemsPath, new { productId, variantId, quantity = 2 })).StatusCode);

        // 2. Place Order -> triggers Payments module Stripe Checkout Session initiation
        var placed = await PlaceOrderAsync(customer1, "stripe-e2e-idem-001", couponCode: "WELCOME10", expectedTotal: 155.52m);
        Assert.Equal(OrderStatus.PendingPayment, placed.Order.Status);
        Assert.Equal("stripe", placed.Payment.Provider);
        Assert.NotNull(placed.Payment.SessionId);
        Assert.StartsWith("cs_test_", placed.Payment.SessionId);
        Assert.NotNull(placed.Payment.CheckoutUrl);
        Assert.StartsWith("https://checkout.stripe.com/c/pay/", placed.Payment.CheckoutUrl);
        Assert.NotNull(placed.Payment.ExpiresAtUtc);
        Assert.Equal(1, factory.StubGateway!.CreateSessionCalls);

        // 3. Session status before webhook is Pending and NOT confirmed (redirect page never fulfills!)
        var preStatus = await customer1.GetFromJsonAsync<CheckoutSessionStatusDto>(
            $"/api/payments/sessions/{placed.Payment.SessionId}", ApiJsonOptions);
        Assert.NotNull(preStatus);
        Assert.Equal(PaymentLifecycleStatus.Pending, preStatus.Status);
        Assert.False(preStatus.IsConfirmedByWebhook);

        // Customer isolation enforced on payment endpoints
        Assert.Equal(HttpStatusCode.NotFound,
            (await customer2.GetAsync($"/api/payments/orders/{placed.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await customer2.GetAsync($"/api/payments/sessions/{placed.Payment.SessionId}")).StatusCode);

        // 4. Calling POST /api/payments/orders/{orderId}/checkout-session reuses existing active session idempotently
        var reusedResp = await customer1.PostAsync($"/api/payments/orders/{placed.Order.Id}/checkout-session", null);
        Assert.Equal(HttpStatusCode.OK, reusedResp.StatusCode);
        var reused = (await reusedResp.Content.ReadFromJsonAsync<InitiatedCheckoutPaymentDto>(ApiJsonOptions))!;
        Assert.Equal(placed.Payment.SessionId, reused.SessionId);
        Assert.Equal(1, factory.StubGateway.CreateSessionCalls);

        // 5. Deliver real HMAC-SHA256 signed checkout.session.completed (payment_status = "paid")
        var completedPayload = $$"""
        {
          "id": "evt_sql_cs_completed_001",
          "object": "event",
          "api_version": "2026-11-18.endive",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "checkout.session.completed",
          "data": {
            "object": {
              "id": "{{placed.Payment.SessionId}}",
              "object": "checkout.session",
              "amount_total": 15552,
              "currency": "usd",
              "payment_intent": "pi_test_e2e_001",
              "payment_status": "paid",
              "status": "complete",
              "client_reference_id": "{{placed.Order.Id:D}}",
              "metadata": {
                "order_id": "{{placed.Order.Id:D}}",
                "payment_id": "{{reused.PaymentId:D}}"
              }
            }
          }
        }
        """;

        var webhookResp = await SendSignedStripeWebhookAsync(anonymous, completedPayload);
        Assert.Equal(HttpStatusCode.OK, webhookResp.StatusCode);
        var webhookResult = (await webhookResp.Content.ReadFromJsonAsync<StripeWebhookResultDto>(ApiJsonOptions))!;
        Assert.True(webhookResult.Processed);
        Assert.False(webhookResult.Duplicate);

        // 6. Verify Payment (Succeeded), Order (Paid/Captured), and Inventory (OnHand=8, Reserved=0)
        var paymentAfter = await customer1.GetFromJsonAsync<PaymentDto>($"/api/payments/orders/{placed.Order.Id}", ApiJsonOptions);
        Assert.NotNull(paymentAfter);
        Assert.Equal(PaymentLifecycleStatus.Succeeded, paymentAfter.Status);
        Assert.Equal("pi_test_e2e_001", paymentAfter.PaymentIntentId);
        Assert.Null(paymentAfter.CheckoutUrl); // No longer exposed once paid

        var postStatus = await customer1.GetFromJsonAsync<CheckoutSessionStatusDto>(
            $"/api/payments/sessions/{placed.Payment.SessionId}", ApiJsonOptions);
        Assert.True(postStatus!.IsConfirmedByWebhook);

        var orderAfter = await customer1.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{placed.Order.Id}", ApiJsonOptions);
        Assert.Equal(OrderStatus.Paid, orderAfter!.Status);
        Assert.Equal(Domain.Orders.Enums.PaymentStatus.Captured, orderAfter.PaymentStatus);

        var invAfter = await admin.GetFromJsonAsync<ProductInventoryDto>($"{InventoryPath}/{productId}?productVariantId={variantId}");
        Assert.Equal(8, invAfter!.TotalOnHand);
        Assert.Equal(0, invAfter.TotalReserved);
        Assert.Equal(8, invAfter.TotalAvailable);

        // 7. Duplicate Stripe event delivery is idempotently ignored
        var replayResp = await SendSignedStripeWebhookAsync(anonymous, completedPayload);
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayResult = (await replayResp.Content.ReadFromJsonAsync<StripeWebhookResultDto>(ApiJsonOptions))!;
        Assert.True(replayResult.Duplicate);
        Assert.False(replayResult.Processed);

        // Verify ProcessedWebhookEvents persistence in payments schema
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var paymentsDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            Assert.True(await paymentsDb.ProcessedWebhookEvents.AnyAsync(
                e => e.Provider == "stripe" && e.ProviderEventId == "evt_sql_cs_completed_001"));
            Assert.Equal(0, await paymentsDb.OutboxMessages.CountAsync(m => m.ProcessedAt == null));
        }

        // 8. Dashboard refund webhook (charge.refunded) synchronizes both Payment and Order -> Refunded
        var refundPayload = $$"""
        {
          "id": "evt_sql_charge_refunded_001",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "charge.refunded",
          "data": {
            "object": {
              "id": "ch_test_e2e_001",
              "object": "charge",
              "amount_refunded": 15552,
              "currency": "usd",
              "payment_intent": "pi_test_e2e_001",
              "metadata": {
                "order_id": "{{placed.Order.Id:D}}",
                "payment_id": "{{reused.PaymentId:D}}"
              }
            }
          }
        }
        """;

        var refundWebhookResp = await SendSignedStripeWebhookAsync(anonymous, refundPayload);
        Assert.Equal(HttpStatusCode.OK, refundWebhookResp.StatusCode);

        var refundedPayment = await customer1.GetFromJsonAsync<PaymentDto>($"/api/payments/orders/{placed.Order.Id}", ApiJsonOptions);
        Assert.Equal(PaymentLifecycleStatus.Refunded, refundedPayment!.Status);

        var refundedOrder = await customer1.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{placed.Order.Id}", ApiJsonOptions);
        Assert.Equal(OrderStatus.Refunded, refundedOrder!.Status);
    }

    [SqlServerFact]
    public async Task Card_decline_expired_session_and_async_payment_failure_release_stock_and_never_mark_paid()
    {
        var factory = await shared.ResetAndGetFactoryAsync();

        using var admin = factory.CreateAdminClient();
        using var customer = factory.CreateCustomerClient("customer-fail");
        using var anonymous = factory.CreateClient();

        var (productId, variantId) = await SeedInventoryProductAsync(admin, price: 50.00m, initialStock: 10);

        // --- Scenario A: Card decline inside open Checkout Session, followed by checkout.session.expired ---
        Assert.Equal(HttpStatusCode.OK,
            (await customer.PostAsJsonAsync(CartItemsPath, new { productId, variantId, quantity = 2 })).StatusCode);
        var orderA = await PlaceOrderAsync(customer, "stripe-fail-idem-A", couponCode: null, expectedTotal: null);

        var invReservedA = await admin.GetFromJsonAsync<ProductInventoryDto>($"{InventoryPath}/{productId}?productVariantId={variantId}");
        Assert.Equal(2, invReservedA!.TotalReserved);
        Assert.Equal(8, invReservedA.TotalAvailable);

        // Card decline (insufficient_funds)
        var declinePayload = $$"""
        {
          "id": "evt_sql_decline_A",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "payment_intent.payment_failed",
          "data": {
            "object": {
              "id": "pi_test_decline_A",
              "object": "payment_intent",
              "amount": {{(long)(orderA.Order.TotalAmount * 100)}},
              "currency": "usd",
              "metadata": { "order_id": "{{orderA.Order.Id:D}}" },
              "last_payment_error": {
                "code": "card_declined",
                "decline_code": "insufficient_funds",
                "message": "Your card has insufficient funds."
              }
            }
          }
        }
        """;
        Assert.Equal(HttpStatusCode.OK, (await SendSignedStripeWebhookAsync(anonymous, declinePayload)).StatusCode);

        var paymentA = await customer.GetFromJsonAsync<PaymentDto>($"/api/payments/orders/{orderA.Order.Id}", ApiJsonOptions);
        Assert.Equal(PaymentLifecycleStatus.Pending, paymentA!.Status);
        Assert.Equal(1, paymentA.FailureCount);
        Assert.Equal("insufficient_funds", paymentA.FailureCode);

        // Customer abandons session -> checkout.session.expired
        var expiredPayload = $$"""
        {
          "id": "evt_sql_expired_A",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "checkout.session.expired",
          "data": {
            "object": {
              "id": "{{orderA.Payment.SessionId}}",
              "object": "checkout.session",
              "amount_total": {{(long)(orderA.Order.TotalAmount * 100)}},
              "currency": "usd",
              "payment_status": "unpaid",
              "status": "expired",
              "client_reference_id": "{{orderA.Order.Id:D}}",
              "metadata": { "order_id": "{{orderA.Order.Id:D}}" }
            }
          }
        }
        """;
        Assert.Equal(HttpStatusCode.OK, (await SendSignedStripeWebhookAsync(anonymous, expiredPayload)).StatusCode);

        var expiredOrderA = await customer.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{orderA.Order.Id}", ApiJsonOptions);
        Assert.Equal(OrderStatus.Cancelled, expiredOrderA!.Status);
        var invAfterA = await admin.GetFromJsonAsync<ProductInventoryDto>($"{InventoryPath}/{productId}?productVariantId={variantId}");
        Assert.Equal(10, invAfterA!.TotalOnHand);
        Assert.Equal(0, invAfterA.TotalReserved);
        Assert.Equal(10, invAfterA.TotalAvailable);

        // --- Scenario B: Async payment completed unpaid -> Processing -> async_payment_failed -> Order PaymentFailed + stock released ---
        Assert.Equal(HttpStatusCode.OK,
            (await customer.PostAsJsonAsync(CartItemsPath, new { productId, variantId, quantity = 1 })).StatusCode);
        var orderB = await PlaceOrderAsync(customer, "stripe-fail-idem-B", couponCode: null, expectedTotal: null);

        var unpaidCompletedPayload = $$"""
        {
          "id": "evt_sql_async_unpaid_B",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "checkout.session.completed",
          "data": {
            "object": {
              "id": "{{orderB.Payment.SessionId}}",
              "object": "checkout.session",
              "amount_total": {{(long)(orderB.Order.TotalAmount * 100)}},
              "currency": "usd",
              "payment_intent": "pi_test_async_B",
              "payment_status": "unpaid",
              "status": "complete",
              "client_reference_id": "{{orderB.Order.Id:D}}",
              "metadata": { "order_id": "{{orderB.Order.Id:D}}" }
            }
          }
        }
        """;
        Assert.Equal(HttpStatusCode.OK, (await SendSignedStripeWebhookAsync(anonymous, unpaidCompletedPayload)).StatusCode);

        var processingPaymentB = await customer.GetFromJsonAsync<PaymentDto>($"/api/payments/orders/{orderB.Order.Id}", ApiJsonOptions);
        Assert.Equal(PaymentLifecycleStatus.Processing, processingPaymentB!.Status);
        var stillPendingOrderB = await customer.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{orderB.Order.Id}", ApiJsonOptions);
        Assert.Equal(OrderStatus.PendingPayment, stillPendingOrderB!.Status); // Must NOT be Paid yet!

        var asyncFailedPayload = $$"""
        {
          "id": "evt_sql_async_failed_B",
          "object": "event",
          "created": {{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},
          "type": "checkout.session.async_payment_failed",
          "data": {
            "object": {
              "id": "{{orderB.Payment.SessionId}}",
              "object": "checkout.session",
              "amount_total": {{(long)(orderB.Order.TotalAmount * 100)}},
              "currency": "usd",
              "payment_intent": "pi_test_async_B",
              "payment_status": "unpaid",
              "status": "complete",
              "client_reference_id": "{{orderB.Order.Id:D}}",
              "metadata": { "order_id": "{{orderB.Order.Id:D}}" }
            }
          }
        }
        """;
        Assert.Equal(HttpStatusCode.OK, (await SendSignedStripeWebhookAsync(anonymous, asyncFailedPayload)).StatusCode);

        var failedOrderB = await customer.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{orderB.Order.Id}", ApiJsonOptions);
        Assert.Equal(OrderStatus.PaymentFailed, failedOrderB!.Status);
        var invAfterB = await admin.GetFromJsonAsync<ProductInventoryDto>($"{InventoryPath}/{productId}?productVariantId={variantId}");
        Assert.Equal(10, invAfterB!.TotalOnHand);
        Assert.Equal(0, invAfterB.TotalReserved);
        Assert.Equal(10, invAfterB.TotalAvailable);
    }

    private static async Task MigrateAllAsync(PaymentsApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CartDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
    }

    private static async Task<(Guid ProductId, Guid VariantId)> SeedInventoryProductAsync(
        HttpClient admin, decimal price, int initialStock)
    {
        var whResp = await admin.PostAsJsonAsync(WarehousesPath, new
        {
            code = $"WH-PAY-{Guid.NewGuid():N}"[..14],
            name = "Payments Hub",
            addressLine = "10 Nile St",
            city = "Cairo",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, whResp.StatusCode);
        var warehouse = (await whResp.Content.ReadFromJsonAsync<WarehouseDto>())!;

        var prodResp = await admin.PostAsJsonAsync(ProductsAdminPath, new
        {
            name = "Alpine Parka",
            sku = $"PARKA-{Guid.NewGuid():N}"[..12],
            basePrice = price
        });
        Assert.Equal(HttpStatusCode.Created, prodResp.StatusCode);
        var productId = (await prodResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ProductId;
        var etag = prodResp.Headers.ETag!.ToString();

        using var variantReq = new HttpRequestMessage(HttpMethod.Post, $"{ProductsAdminPath}/{productId}/variants")
        {
            Content = JsonContent.Create(new
            {
                size = "M",
                color = "Navy",
                variantSKU = $"VAR-{Guid.NewGuid():N}"[..12],
                stockQuantity = 0
            })
        };
        variantReq.Headers.TryAddWithoutValidation("If-Match", etag);
        var variantResp = await admin.SendAsync(variantReq);
        Assert.Equal(HttpStatusCode.OK, variantResp.StatusCode);
        var variantId = (await variantResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ResourceId!.Value;

        var receiveResp = await admin.PostAsJsonAsync($"{InventoryPath}/receive", new
        {
            productId,
            productVariantId = variantId,
            warehouseId = warehouse.Id,
            quantity = initialStock,
            reason = "Initial stock"
        });
        Assert.Equal(HttpStatusCode.OK, receiveResp.StatusCode);
        return (productId, variantId);
    }

    private static async Task<PlaceOrderResultDto> PlaceOrderAsync(
        HttpClient customer, string idempotencyKey, string? couponCode, decimal? expectedTotal)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress = new
                {
                    recipientName = "Jane Doe",
                    line1 = "123 Nile St",
                    city = "Cairo",
                    postalCode = "11511",
                    country = "Egypt"
                },
                shippingMethodCode = "standard",
                couponCode,
                expectedTotal
            })
        };
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        var resp = await customer.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<PlaceOrderResultDto>(ApiJsonOptions))!;
    }

    private static Task<HttpResponseMessage> SendSignedStripeWebhookAsync(HttpClient anonymous, string rawPayload)
    {
        var sig = PaymentsApiFactory.ComputeStripeSignature(rawPayload, PaymentsApiFactory.DefaultTestWebhookSecret);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhooks/stripe")
        {
            Content = new StringContent(rawPayload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add(StripeWebhooksController.StripeSignatureHeaderName, sig);
        return anonymous.SendAsync(req);
    }
}
