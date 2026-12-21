using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Api.Orders.Controllers;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Orders;
using NorthStar.Infrastructure.Orders.Background;
using NorthStar.Infrastructure.Orders.Payments;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Orders;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Integration.Orders.Tests;

public sealed class OrdersSqlServerIntegrationTests(ReusableSqlDatabaseFixture dbFixture) : IClassFixture<ReusableSqlDatabaseFixture>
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
        var database = await dbFixture.GetCleanEmptyDatabaseAsync();
        await Program.Main(
        [
            "--environment", "Development",
            "--ConnectionStrings:Catalog", database.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--initialize-orders"
        ]);

        await using var services = new ServiceCollection()
            .AddLogging()
            .AddOrdersInfrastructure(database.ConnectionString, paymentOptions: null, isDevelopment: true)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var orders = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();

        Assert.Equal(orders.Database.GetMigrations(), await orders.Database.GetAppliedMigrationsAsync());
        Assert.False(orders.Database.HasPendingModelChanges());

        // Repeatable migrate
        await orders.Database.MigrateAsync();

        // Reversible migrate
        await orders.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        Assert.Empty(await orders.Database.GetAppliedMigrationsAsync());

        // Re-apply cleanly
        await orders.Database.MigrateAsync();
        Assert.Empty(await orders.Orders.ToListAsync());
    }

    [SqlServerFact]
    public async Task End_to_end_checkout_payment_webhook_fulfillment_idempotency_and_snapshot_preservation()
    {
        var database = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var factory = new CatalogApiFactory(database.ConnectionString, environment: "Development");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<CartDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.MigrateAsync();
        }

        using var admin = factory.CreateAdminClient();
        using var customer1 = OrdersHttpContractTests.CreateCustomerClient(factory, "customer-1");
        using var customer2 = OrdersHttpContractTests.CreateCustomerClient(factory, "customer-2");
        using var anonymous = factory.CreateClient();

        // 1. Seed Warehouse + Catalog Product with Variant + Inventory Stock (10 units)
        var whResp = await admin.PostAsJsonAsync(WarehousesPath, new
        {
            code = "WH-ORD",
            name = "Orders Hub",
            addressLine = "10 Nile St",
            city = "Cairo",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, whResp.StatusCode);
        var warehouse = (await whResp.Content.ReadFromJsonAsync<WarehouseDto>())!;

        var prodResp = await admin.PostAsJsonAsync(ProductsAdminPath, new
        {
            name = "Alpine Parka",
            sku = "PARKA-01",
            basePrice = 80.00m
        });
        Assert.Equal(HttpStatusCode.Created, prodResp.StatusCode);
        var productId = (await prodResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ProductId;
        var etag = prodResp.Headers.ETag!.ToString();

        using var variantReq = new HttpRequestMessage(HttpMethod.Post, $"{ProductsAdminPath}/{productId}/variants")
        {
            Content = JsonContent.Create(new { size = "M", color = "Navy", variantSKU = "PARKA-01-M-NVY", stockQuantity = 0 })
        };
        variantReq.Headers.TryAddWithoutValidation("If-Match", etag);
        var variantResp = await admin.SendAsync(variantReq);
        Assert.Equal(HttpStatusCode.OK, variantResp.StatusCode);
        var variantId = (await variantResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ResourceId!.Value;
        etag = variantResp.Headers.ETag!.ToString();

        var receiveResp = await admin.PostAsJsonAsync($"{InventoryPath}/receive", new
        {
            productId,
            productVariantId = variantId,
            warehouseId = warehouse.Id,
            quantity = 10,
            reason = "Initial stock"
        });
        Assert.Equal(HttpStatusCode.OK, receiveResp.StatusCode);

        // 2. Customer 1 adds 2 units to Cart
        var addCartResp = await customer1.PostAsJsonAsync(CartItemsPath, new { productId, variantId, quantity = 2 });
        Assert.Equal(HttpStatusCode.OK, addCartResp.StatusCode);

        // 3. Get Checkout Summary (2 * 80 = 160 -> WELCOME10 gives 16 off, standard shipping free >= 100, tax 8% of 144 = 11.52 -> total 155.52)
        var summaryResp = await customer1.GetAsync("/api/checkout/summary?shippingMethodCode=standard&couponCode=WELCOME10");
        Assert.Equal(HttpStatusCode.OK, summaryResp.StatusCode);
        var summary = (await summaryResp.Content.ReadFromJsonAsync<CheckoutSummaryDto>())!;
        Assert.Equal(160.00m, summary.Subtotal);
        Assert.Equal(16.00m, summary.DiscountAmount);
        Assert.Equal(0.00m, summary.ShippingCost);
        Assert.Equal(11.52m, summary.TaxAmount);
        Assert.Equal(155.52m, summary.TotalAmount);
        Assert.True(summary.CanPlaceOrder);

        var shippingAddress = new
        {
            recipientName = "Jane Doe",
            line1 = "123 Nile St",
            city = "Cairo",
            postalCode = "11511",
            country = "Egypt"
        };

        // 4. Validate Checkout
        var validateResp = await customer1.PostAsJsonAsync("/api/checkout/validate", new
        {
            shippingAddress,
            shippingMethodCode = "standard",
            couponCode = "WELCOME10",
            expectedTotal = 155.52m
        });
        Assert.Equal(HttpStatusCode.OK, validateResp.StatusCode);

        // 5. Place Order with Idempotency-Key
        const string idempotencyKey = "checkout-idem-key-001";
        using var placeReq = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress,
                shippingMethodCode = "standard",
                couponCode = "WELCOME10",
                expectedTotal = 155.52m
            })
        };
        placeReq.Headers.Add("Idempotency-Key", idempotencyKey);
        var placeResp = await customer1.SendAsync(placeReq);
        Assert.Equal(HttpStatusCode.Created, placeResp.StatusCode);
        var placed = (await placeResp.Content.ReadFromJsonAsync<PlaceOrderResultDto>(ApiJsonOptions))!;
        Assert.Equal(OrderStatus.PendingPayment, placed.Order.Status);
        Assert.Equal(155.52m, placed.Order.TotalAmount);
        Assert.NotNull(placed.Order.ReservationId);

        // 6. Replay exact same Idempotency-Key -> returns same order without creating a second one
        using var replayReq = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress,
                shippingMethodCode = "standard",
                couponCode = "WELCOME10",
                expectedTotal = 155.52m
            })
        };
        replayReq.Headers.Add("Idempotency-Key", idempotencyKey);
        var replayResp = await customer1.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.Created, replayResp.StatusCode);
        var replayed = (await replayResp.Content.ReadFromJsonAsync<PlaceOrderResultDto>(ApiJsonOptions))!;
        Assert.Equal(placed.Order.Id, replayed.Order.Id);

        // 7. Customer 2 cannot read Customer 1's order (404 Not Found)
        var intruderResp = await customer2.GetAsync($"/api/orders/{placed.Order.Id}");
        Assert.Equal(HttpStatusCode.NotFound, intruderResp.StatusCode);

        // 8. Inventory now shows OnHand=10, Reserved=2, Available=8
        var invDuringPending = await admin.GetFromJsonAsync<ProductInventoryDto>($"{InventoryPath}/{productId}?productVariantId={variantId}");
        Assert.Equal(10, invDuringPending!.TotalOnHand);
        Assert.Equal(2, invDuringPending.TotalReserved);
        Assert.Equal(8, invDuringPending.TotalAvailable);

        // 9. Signed Payment Webhook confirms payment -> Order becomes Paid and Inventory is fulfilled (OnHand=8, Reserved=0, Available=8)
        var webhookPayload = JsonSerializer.Serialize(new
        {
            eventId = "evt_sql_paid_001",
            eventType = PaymentWebhookEventTypes.PaymentSucceeded,
            orderId = placed.Order.Id,
            paymentIntentId = placed.Payment.PaymentIntentId,
            amount = placed.Order.TotalAmount,
            currency = "USD"
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var webhookSecret = factory.Services.GetRequiredService<PaymentGatewayOptions>().WebhookSecret;
        Assert.False(string.IsNullOrWhiteSpace(webhookSecret));
        var signature = SimulatedPaymentGateway.ComputeSignature(webhookPayload, timestamp, webhookSecret!);

        using var webhookReq = new HttpRequestMessage(HttpMethod.Post, "/api/orders/payments/webhook")
        {
            Content = new StringContent(webhookPayload, Encoding.UTF8, "application/json")
        };
        webhookReq.Headers.Add(PaymentWebhooksController.SignatureHeaderName, signature);
        webhookReq.Headers.Add(PaymentWebhooksController.TimestampHeaderName, timestamp);
        var webhookResp = await anonymous.SendAsync(webhookReq);
        Assert.Equal(HttpStatusCode.OK, webhookResp.StatusCode);

        var invAfterPaid = await admin.GetFromJsonAsync<ProductInventoryDto>($"{InventoryPath}/{productId}?productVariantId={variantId}");
        Assert.Equal(8, invAfterPaid!.TotalOnHand);
        Assert.Equal(0, invAfterPaid.TotalReserved);
        Assert.Equal(8, invAfterPaid.TotalAvailable);

        // 10. Admin advances lifecycle: Paid -> Processing -> Shipped -> Delivered
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/orders/{placed.Order.Id}/process", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/admin/orders/{placed.Order.Id}/ship", new { carrier = "DHL", trackingNumber = "DHL-123" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/orders/{placed.Order.Id}/deliver", null)).StatusCode);

        // 11. Historical snapshot survives Catalog product update AND soft-delete!
        using var updateProdReq = new HttpRequestMessage(HttpMethod.Put, $"{ProductsAdminPath}/{productId}")
        {
            Content = JsonContent.Create(new { name = "Renamed Parka", description = "Updated", basePrice = 250.00m, sku = "PARKA-NEW", isFeatured = false })
        };
        updateProdReq.Headers.TryAddWithoutValidation("If-Match", etag);
        var updateResp = await admin.SendAsync(updateProdReq);
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        etag = updateResp.Headers.ETag!.ToString();

        using var deleteProdReq = new HttpRequestMessage(HttpMethod.Delete, $"{ProductsAdminPath}/{productId}");
        deleteProdReq.Headers.TryAddWithoutValidation("If-Match", etag);
        var deleteResp = await admin.SendAsync(deleteProdReq);
        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);

        var historicalOrder = await customer1.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{placed.Order.Id}", ApiJsonOptions);
        Assert.NotNull(historicalOrder);
        Assert.Equal(OrderStatus.Delivered, historicalOrder.Status);
        var historicalItem = Assert.Single(historicalOrder.Items);
        Assert.Equal("Alpine Parka", historicalItem.ProductName);
        Assert.Equal("PARKA-01-M-NVY", historicalItem.EffectiveSku);
        Assert.Equal(80.00m, historicalItem.UnitPrice);

        // 12. Verify Outbox messages staged and processed + DB immutability of OrderItems
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var ordersDb = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            var pendingOutbox = await ordersDb.OutboxMessages.CountAsync(m => m.ProcessedAt == null);
            Assert.True(pendingOutbox >= 1);

            var processor = scope.ServiceProvider.GetRequiredService<OrdersOutboxProcessor>();
            var published = await processor.ProcessBatchAsync(50, CancellationToken.None);
            Assert.True(published >= 1);

            // Check SQL constraint on OrderItems Quantity > 0 (SQL 547)
            var badQty = await Assert.ThrowsAsync<SqlException>(() => ordersDb.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT orders.OrderItems (Id, OrderId, ProductId, ProductName, ProductSku, Currency, Quantity, UnitPrice, LineTotal)
                VALUES ({Guid.NewGuid()}, {placed.Order.Id}, {Guid.NewGuid()}, 'Bad', 'BAD', 'USD', 0, 10, 0);
                """));
            Assert.Equal(547, badQty.Number);
        }
    }
}
