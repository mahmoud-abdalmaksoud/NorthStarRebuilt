using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Admin.Customers;
using NorthStar.Application.Admin.Dashboard;
using NorthStar.Application.Admin.Reports;
using NorthStar.Application.Admin.System;
using NorthStar.Application.Catalog.Categories;
using NorthStar.Application.Common.Security;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;
using NorthStar.Persistence.Orders;
using NorthStar.Persistence.Payments;
using NorthStar.Persistence.Payments.Entities;
using NorthStar.Persistence.Wishlist;
using Xunit;
using PaymentEntity = NorthStar.Domain.Payments.Payment;
using PaymentIdVO = NorthStar.Domain.Payments.ValueObjects.PaymentId;
using PaymentMoney = NorthStar.Domain.Payments.ValueObjects.Money;
using PaymentCurrency = NorthStar.Domain.Payments.ValueObjects.Currency;

namespace NorthStar.Admin.Tests;

public sealed class OrdersPaymentsBiIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task OrdersAdmin_MultiWarehouseShipmentsNotesPrivacyAndPhysicalReturns_WorkEndToEnd()
    {
        await using var factory = new AdminApiTestFactory();
        await factory.InitializeDatabaseAsync();

        var (adminClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "orders.super@northstar.test", "Orders Super", StaffRoles.SuperAdmin);

        // Register & sign in a real customer
        var customerClient = factory.CreateClient();
        using var regRes = await customerClient.PostAsJsonAsync("/api/auth/register", new
        {
            email = "buyer.orders@example.com",
            password = "Customer-Password-123!@#",
            fullName = "Jordan Buyer"
        });
        regRes.EnsureSuccessStatusCode();
        var regJson = await regRes.Content.ReadFromJsonAsync<JsonElement>();
        var customerId = regJson.GetProperty("id").GetString()!;
        using var loginRes = await customerClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = "buyer.orders@example.com",
            password = "Customer-Password-123!@#"
        });
        loginRes.EnsureSuccessStatusCode();
        var customerToken = (await loginRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        customerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", customerToken);

        // Seed brand, category, product, variant, and 2 warehouses with stock
        using var brandRes = await adminClient.PostAsJsonAsync("/api/catalog/admin/brands", new { name = "Alpine" });
        brandRes.EnsureSuccessStatusCode();
        var brandId = (await brandRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var catRes = await adminClient.PostAsJsonAsync("/api/catalog/admin/categories", new { name = "Jackets", isVisible = true });
        catRes.EnsureSuccessStatusCode();
        var cat = (await catRes.Content.ReadFromJsonAsync<AdminCategorySummaryDto>())!;

        using var prodRes = await adminClient.PostAsJsonAsync("/api/catalog/admin/products", new
        {
            name = "Summit Shell",
            description = "Waterproof alpine shell",
            sku = "ALP-SHL-01",
            basePrice = 120.00m,
            brandId,
            categoryId = cat.Id
        });
        prodRes.EnsureSuccessStatusCode();
        var productId = (await prodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("productId").GetGuid();

        using var wh1Res = await adminClient.PostAsJsonAsync("/api/warehouses", new
        {
            code = "WH-WEST", name = "West Hub", addressLine = "1 West Way", city = "Reno", stateOrProvince = "NV", postalCode = "89501", country = "US"
        });
        wh1Res.EnsureSuccessStatusCode();
        var wh1Id = (await wh1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var wh2Res = await adminClient.PostAsJsonAsync("/api/warehouses", new
        {
            code = "WH-EAST", name = "East Hub", addressLine = "2 East Way", city = "Newark", stateOrProvince = "NJ", postalCode = "07102", country = "US"
        });
        wh2Res.EnsureSuccessStatusCode();
        var wh2Id = (await wh2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Receive 5 units in WH-WEST and 5 units in WH-EAST
        foreach (var wh in new[] { wh1Id, wh2Id })
        {
            using var rcv = await adminClient.PostAsJsonAsync("/api/inventory/receive", new
            {
                productId, warehouseId = wh, quantity = 5, reason = "Initial stock"
            });
            rcv.EnsureSuccessStatusCode();
        }

        // Seed a Paid Order with 3 units reserved across BOTH warehouses (2 in WH-WEST, 1 in WH-EAST)
        var orderId = Guid.CreateVersion7();
        Guid orderItemId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var invRes = scope.ServiceProvider.GetRequiredService<IInventoryReservationService>();
            var reserveResult = await invRes.ReserveForOrderAsync(new ReserveOrderStockRequest(
                orderId,
                [
                    new ReserveOrderStockItemRequest(productId, null, 2, wh1Id),
                    new ReserveOrderStockItemRequest(productId, null, 1, wh2Id)
                ],
                customerId), CancellationToken.None);
            Assert.True(reserveResult.IsSuccess);
            var fulfillResult = await invRes.FulfillReservationAsync(reserveResult.Value.Id, "payment-webhook", CancellationToken.None);
            Assert.True(fulfillResult.IsSuccess);

            var ordersDb = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            var nowUtc = factory.Clock.GetUtcNow().UtcDateTime;
            var usd = Currency.From("USD");
            var snapshot = ProductSnapshot.Create(
                productId, null, "Summit Shell", "ALP-SHL-01",
                imageUrl: "https://cdn.northstar.test/img/" + new string('a', 600) + ".jpg",
                categoryId: cat.Id, categoryName: cat.Name);
            var order = Order.Create(
                OrderId.From(orderId),
                OrderNumber.From("NS-2026-10001"),
                CustomerId.From(customerId),
                [new OrderItemDraft(snapshot, Money.From(120.00m, usd), 3)],
                Address.Create("Jordan Buyer", "500 Main St", "Suite 2", "Denver", "CO", "80202", "US", "555-0100"),
                null,
                ShippingSelection.Create("standard", "Standard Shipping", Money.From(0m, usd)),
                Money.Zero(usd),
                Money.From(28.80m, usd),
                null,
                nowUtc);
            order.AttachReservation(reserveResult.Value.Id, nowUtc.AddMinutes(15), nowUtc);
            order.AttachPaymentIntent("stripe", "pi_test_10001", nowUtc);
            order.MarkAsPaid("pi_test_10001", order.TotalAmount, nowUtc);
            ordersDb.Orders.Add(order);
            await ordersDb.SaveChangesAsync();
            orderItemId = order.Items.Single().Id.Value;
        }

        // Search via POST /api/admin/orders/search by customer email (no PII in URL!)
        using var searchRes = await adminClient.PostAsJsonAsync("/api/admin/orders/search", new
        {
            customerQuery = "buyer.orders@example.com",
            attentionOnly = true
        });
        searchRes.EnsureSuccessStatusCode();
        var searchJson = await searchRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, searchJson.GetProperty("totalCount").GetInt32());

        // Process order -> MUST split into 2 warehouse shipments (WH-WEST & WH-EAST)
        using var processRes = await adminClient.PostAsync($"/api/admin/orders/{orderId:D}/process", null);
        processRes.EnsureSuccessStatusCode();
        var afterProcess = (await processRes.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions))!;
        Assert.Equal(OrderStatus.Processing, afterProcess.Status);
        Assert.Equal(2, afterProcess.Shipments.Count);

        // Dispatch shipment 1 -> order MUST still be Processing
        var s1 = afterProcess.Shipments[0];
        var s2 = afterProcess.Shipments[1];
        using var d1 = await adminClient.PostAsJsonAsync($"/api/admin/orders/{orderId:D}/shipments/{s1.Id:D}/dispatch", new
        {
            carrier = "UPS", trackingNumber = "1Z999AA101"
        });
        d1.EnsureSuccessStatusCode();
        var afterD1 = (await d1.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions))!;
        Assert.Equal(OrderStatus.Processing, afterD1.Status);

        // Dispatch shipment 2 -> order MUST auto-transition to Shipped
        using var d2 = await adminClient.PostAsJsonAsync($"/api/admin/orders/{orderId:D}/shipments/{s2.Id:D}/dispatch", new
        {
            carrier = "UPS", trackingNumber = "1Z999AA102"
        });
        d2.EnsureSuccessStatusCode();
        var afterD2 = (await d2.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions))!;
        Assert.Equal(OrderStatus.Shipped, afterD2.Status);
        Assert.Equal("UPS", afterD2.ShippingCarrier);
        Assert.Contains("1Z999AA101", afterD2.ShippingTrackingNumber);

        // Deliver both shipments -> order MUST auto-transition to Delivered on the second delivery
        using var del1 = await adminClient.PostAsync($"/api/admin/orders/{orderId:D}/shipments/{s1.Id:D}/deliver", null);
        del1.EnsureSuccessStatusCode();
        Assert.Equal(OrderStatus.Shipped, (await del1.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions))!.Status);

        using var del2 = await adminClient.PostAsync($"/api/admin/orders/{orderId:D}/shipments/{s2.Id:D}/deliver", null);
        del2.EnsureSuccessStatusCode();
        Assert.Equal(OrderStatus.Delivered, (await del2.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions))!.Status);

        // Staff note MUST appear in admin order detail and NEVER in customer order detail!
        using var noteRes = await adminClient.PostAsJsonAsync($"/api/admin/orders/{orderId:D}/notes", new
        {
            body = "VIP_INTERNAL_STAFF_NOTE_DO_NOT_LEAK"
        });
        Assert.Equal(HttpStatusCode.Created, noteRes.StatusCode);

        using var adminDetailRes = await adminClient.GetAsync($"/api/admin/orders/{orderId:D}");
        adminDetailRes.EnsureSuccessStatusCode();
        var adminDetailBody = await adminDetailRes.Content.ReadAsStringAsync();
        Assert.Contains("VIP_INTERNAL_STAFF_NOTE_DO_NOT_LEAK", adminDetailBody);

        using var custDetailRes = await customerClient.GetAsync($"/api/orders/{orderId:D}");
        custDetailRes.EnsureSuccessStatusCode();
        var custDetailBody = await custDetailRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("VIP_INTERNAL_STAFF_NOTE_DO_NOT_LEAK", custDetailBody);

        // Physical return: 1 Sellable (restocks WH-WEST from 3 -> 4) + 1 Damaged (does NOT restock!)
        var stockBeforeReturn = await adminClient.GetFromJsonAsync<ProductInventoryDto>($"/api/inventory/{productId:D}");
        Assert.Equal(7, stockBeforeReturn!.TotalOnHand); // 10 - 3 fulfilled = 7

        var returnIdem = $"ret-{Guid.NewGuid():N}";
        using var retReq = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/orders/{orderId:D}/returns")
        {
            Content = JsonContent.Create(new
            {
                reason = "Customer kept 1, returned 2 (1 unopened, 1 torn sleeve)",
                items = new object[]
                {
                    new { orderItemId, quantity = 1, condition = "Sellable", destinationWarehouseId = wh1Id },
                    new { orderItemId, quantity = 1, condition = "Damaged" }
                }
            })
        };
        retReq.Headers.TryAddWithoutValidation("Idempotency-Key", returnIdem);
        using var retRes = await adminClient.SendAsync(retReq);
        Assert.Equal(HttpStatusCode.Created, retRes.StatusCode);
        var returnDto = (await retRes.Content.ReadFromJsonAsync<AdminOrderReturnDto>())!;
        Assert.True(returnDto.Items.Single(i => i.Condition == "Sellable").Restocked);
        Assert.False(returnDto.Items.Single(i => i.Condition == "Damaged").Restocked);

        // Replay with same Idempotency-Key -> stock MUST stay 8 (7 + 1 sellable, NOT 9!)
        using var retReplay = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/orders/{orderId:D}/returns")
        {
            Content = JsonContent.Create(new
            {
                reason = "Replay",
                items = new object[] { new { orderItemId, quantity = 1, condition = "Sellable", destinationWarehouseId = wh1Id } }
            })
        };
        retReplay.Headers.TryAddWithoutValidation("Idempotency-Key", returnIdem);
        using var retReplayRes = await adminClient.SendAsync(retReplay);
        retReplayRes.EnsureSuccessStatusCode();

        var stockAfterReturn = await adminClient.GetFromJsonAsync<ProductInventoryDto>($"/api/inventory/{productId:D}");
        Assert.Equal(8, stockAfterReturn!.TotalOnHand);

        // Over-returning (2 more when only 1 of 3 remains) MUST fail with 409 Conflict!
        using var overRetRes = await adminClient.PostAsJsonAsync($"/api/admin/orders/{orderId:D}/returns", new
        {
            reason = "Excess return attempt",
            items = new object[] { new { orderItemId, quantity = 2, condition = "Damaged" } }
        });
        Assert.Equal(HttpStatusCode.Conflict, overRetRes.StatusCode);
    }

    [Fact]
    public async Task DashboardBiReportsWishlistAndPaymentLedger_RoleScopedAndAccurate()
    {
        await using var factory = new AdminApiTestFactory();
        await factory.InitializeDatabaseAsync();

        var (superClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "bi.super@northstar.test", "BI Super", StaffRoles.SuperAdmin);
        var (orderMgrClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "bi.orders@northstar.test", "Order Mgr", StaffRoles.OrderManager);
        var (analyticsClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "bi.analyst@northstar.test", "Analyst", StaffRoles.AnalyticsViewer);

        // Register & sign in customer + create product + wishlist add & clear
        var customerClient = factory.CreateClient();
        using var regRes = await customerClient.PostAsJsonAsync("/api/auth/register", new
        {
            email = "vip.shopper@example.com",
            password = "Customer-Password-123!@#",
            fullName = "Dana Shopper"
        });
        regRes.EnsureSuccessStatusCode();
        var regJson = await regRes.Content.ReadFromJsonAsync<JsonElement>();
        var customerId = regJson.GetProperty("id").GetString()!;
        using var loginRes = await customerClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = "vip.shopper@example.com",
            password = "Customer-Password-123!@#"
        });
        loginRes.EnsureSuccessStatusCode();
        customerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", (await loginRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!);

        using var brandRes = await superClient.PostAsJsonAsync("/api/catalog/admin/brands", new { name = "Vanguard" });
        brandRes.EnsureSuccessStatusCode();
        var brandId = (await brandRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var catRes = await superClient.PostAsJsonAsync("/api/catalog/admin/categories", new { name = "=FormulaCat", isVisible = true });
        catRes.EnsureSuccessStatusCode();
        var cat = (await catRes.Content.ReadFromJsonAsync<AdminCategorySummaryDto>())!;

        using var prodRes = await superClient.PostAsJsonAsync("/api/catalog/admin/products", new
        {
            name = "Merino Sweater",
            description = "Fine wool",
            sku = "VNG-SWT-01",
            basePrice = 95.00m,
            brandId,
            categoryId = cat.Id
        });
        prodRes.EnsureSuccessStatusCode();
        var productId = (await prodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("productId").GetGuid();

        // Customer adds to wishlist, clears it, then adds back -> MUST record 2 Adds and 1 Remove in aggregate table!
        using var wlAdd1 = await customerClient.PostAsJsonAsync("/api/wishlist/items", new { productId });
        wlAdd1.EnsureSuccessStatusCode();
        using var wlClear = await customerClient.DeleteAsync("/api/wishlist/items");
        wlClear.EnsureSuccessStatusCode();
        using var wlAdd2 = await customerClient.PostAsJsonAsync("/api/wishlist/items", new { productId });
        wlAdd2.EnsureSuccessStatusCode();

        // Seed confirmed Capture (200.00), Partial External Refund (50.00), and LateCapture exception in PaymentTransactions
        var orderId = Guid.CreateVersion7();
        var paymentId = Guid.CreateVersion7();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var payDb = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            var nowUtc = factory.Clock.GetUtcNow().UtcDateTime;
            var usd = PaymentCurrency.From("USD");
            var pay = PaymentEntity.Create(PaymentIdVO.From(paymentId), orderId, "NS-2026-20001", customerId, "stripe", PaymentMoney.From(200.00m, usd), nowUtc);
            pay.AttachCheckoutSession("cs_test_20001", "https://checkout.stripe.test/cs_test_20001", nowUtc.AddMinutes(30), "pi_test_20001", nowUtc);
            pay.MarkSucceeded("pi_test_20001", PaymentMoney.From(200.00m, usd), nowUtc);
            payDb.Payments.Add(pay);

            payDb.PaymentTransactions.AddRange(
                new PaymentTransaction
                {
                    Id = Guid.CreateVersion7(), PaymentId = paymentId, OrderId = orderId, CustomerId = customerId,
                    TransactionType = "Capture", IsPrimaryPayment = true, Provider = "stripe", ProviderTransactionId = "cap-pi_test_20001",
                    Amount = 200.00m, Currency = "USD", ProviderOccurredAtUtc = nowUtc, RecordedAtUtc = nowUtc
                },
                new PaymentTransaction
                {
                    Id = Guid.CreateVersion7(), PaymentId = paymentId, OrderId = orderId, CustomerId = customerId,
                    TransactionType = "Refund", IsPrimaryPayment = true, Provider = "stripe", ProviderTransactionId = "ref-re_ext_001",
                    Amount = 50.00m, Currency = "USD", IsPartialRefund = true, IsExternallyInitiated = true, Reason = "Stripe dashboard courtesy credit",
                    ProviderOccurredAtUtc = nowUtc, RecordedAtUtc = nowUtc
                },
                new PaymentTransaction
                {
                    Id = Guid.CreateVersion7(), PaymentId = paymentId, OrderId = orderId, CustomerId = customerId,
                    TransactionType = "LateCapture", IsPrimaryPayment = false, Provider = "stripe", ProviderTransactionId = "late-cap-pi_late_99",
                    Amount = 45.00m, Currency = "USD", IsExternallyInitiated = true, Reason = "Late arrival",
                    ProviderOccurredAtUtc = nowUtc, RecordedAtUtc = nowUtc
                });
            await payDb.SaveChangesAsync();
        }

        // 1. Dashboard operations MUST be role-scoped!
        var orderMgrOps = await orderMgrClient.GetFromJsonAsync<DashboardOperationsDto>("/api/admin/dashboard/operations", JsonOptions);
        Assert.NotNull(orderMgrOps!.Orders);
        Assert.NotNull(orderMgrOps.PaymentExceptions);
        Assert.NotNull(orderMgrOps.InventoryAlerts); // OrderManager has inventory.read
        Assert.Null(orderMgrOps.Catalog);
        Assert.Null(orderMgrOps.Customers);

        var analystOps = await analyticsClient.GetFromJsonAsync<DashboardOperationsDto>("/api/admin/dashboard/operations", JsonOptions);
        Assert.Null(analystOps!.Orders);
        Assert.Null(analystOps.Catalog);
        Assert.Null(analystOps.Customers);

        var superOps = await superClient.GetFromJsonAsync<DashboardOperationsDto>("/api/admin/dashboard/operations", JsonOptions);
        Assert.NotNull(superOps!.Catalog);
        Assert.NotNull(superOps.InventoryAlerts);
        Assert.NotNull(superOps.Customers);
        Assert.Equal(1, superOps.Customers!.TotalCustomers); // Staff accounts excluded!

        // 2. Dashboard analytics & Sales/Refunds reports reflect exact confirmed net receipts (200 - 50 = 150)
        var analytics = await analyticsClient.GetFromJsonAsync<DashboardAnalyticsDto>("/api/admin/dashboard/analytics?preset=7d");
        Assert.Equal(200.00m, analytics!.Revenue!.ConfirmedGrossReceipts);
        Assert.Equal(50.00m, analytics.Revenue.ConfirmedRefunds);
        Assert.Equal(150.00m, analytics.Revenue.ConfirmedNetReceipts);
        Assert.Equal(1, analytics.Revenue.PartialRefundCount);
        Assert.Equal(1, analytics.Revenue.ExternalRefundCount);
        Assert.Equal(1, analytics.Revenue.OpenExceptionCount);

        // 3. Payment ledger & exceptions endpoint
        var ledger = await orderMgrClient.GetFromJsonAsync<OrderPaymentLedgerDto>($"/api/admin/payments/orders/{orderId:D}");
        Assert.Equal(150.00m, ledger!.NetConfirmedAmount);
        Assert.True(ledger.HasExceptions);

        // 4. Customer directory excludes staff & composes confirmed net spend (150.00)
        var customersPage = await superClient.GetFromJsonAsync<AdminCustomerPageDto>("/api/admin/customers");
        Assert.Single(customersPage!.Items);
        Assert.Equal("vip.shopper@example.com", customersPage.Items[0].Email);
        Assert.Equal(150.00m, customersPage.Items[0].ConfirmedNetSpend);

        // 5. Wishlist insights report records 2 adds, 1 remove (from Clear!), 1 active save, and opportunity!
        var wlReport = await analyticsClient.GetFromJsonAsync<WishlistInsightsReportDto>("/api/admin/reports/wishlist?preset=7d");
        Assert.Equal(1, wlReport!.TotalActiveSaves);
        Assert.Equal(2, wlReport.PeriodTotalAdds);
        Assert.Equal(1, wlReport.PeriodTotalRemoves);
        Assert.Single(wlReport.HighWishlistLowSalesOpportunities);
        Assert.Equal("Merino Sweater", wlReport.HighWishlistLowSalesOpportunities[0].ProductName);

        // 6. Permission-filtered CSV export & spreadsheet formula neutralization
        using var forbiddenCsv = await orderMgrClient.GetAsync("/api/admin/reports/inventory/export?preset=7d");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenCsv.StatusCode);

        using var wishlistCsvRes = await analyticsClient.GetAsync("/api/admin/reports/wishlist/export?preset=7d");
        wishlistCsvRes.EnsureSuccessStatusCode();
        var csv = await wishlistCsvRes.Content.ReadAsStringAsync();
        Assert.Contains("'=FormulaCat", csv); // Formula injection neutralized!

        // 7. System readiness reports module statuses
        var readiness = await superClient.GetFromJsonAsync<AdminSystemReadinessDto>("/api/admin/system/readiness");
        Assert.Equal(5, readiness!.Modules.Count);
        Assert.Equal(1, readiness.OpenPaymentExceptions);
    }

    [Fact]
    public async Task CashOnDelivery_EndToEnd_CheckoutFulfillmentCashCollectionSecurityAndCancellation_WorkCorrectly()
    {
        await using var factory = new AdminApiTestFactory();
        await factory.InitializeDatabaseAsync();

        var (superClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "cod.super@northstar.test", "COD Super", StaffRoles.SuperAdmin);
        var (orderMgrClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "cod.ordermgr@northstar.test", "COD Order Manager", StaffRoles.OrderManager);
        var (analyticsClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "cod.analyst@northstar.test", "COD Analyst", StaffRoles.AnalyticsViewer);

        // Register & sign in customer
        var customerClient = factory.CreateClient();
        using var regRes = await customerClient.PostAsJsonAsync("/api/auth/register", new
        {
            email = "cod.buyer@example.com",
            password = "Customer-Password-123!@#",
            fullName = "Amira COD"
        });
        regRes.EnsureSuccessStatusCode();

        using var loginRes = await customerClient.PostAsJsonAsync("/api/auth/login", new
        {
            email = "cod.buyer@example.com",
            password = "Customer-Password-123!@#"
        });
        loginRes.EnsureSuccessStatusCode();
        var customerToken = (await loginRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        customerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", customerToken);

        // Seed product + warehouse + stock
        using var prodRes = await superClient.PostAsJsonAsync("/api/catalog/admin/products", new
        {
            name = "Linen Overshirt",
            description = "Breathable linen overshirt",
            sku = "COD-SHIRT-01",
            basePrice = 100.00m
        });
        prodRes.EnsureSuccessStatusCode();
        var productId = (await prodRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("productId").GetGuid();

        using var whRes = await superClient.PostAsJsonAsync("/api/warehouses", new
        {
            code = "WH-COD", name = "COD Hub", addressLine = "10 Nile Ave", city = "Cairo", stateOrProvince = "Cairo", postalCode = "11511", country = "Egypt"
        });
        whRes.EnsureSuccessStatusCode();
        var whId = (await whRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var rcvRes = await superClient.PostAsJsonAsync("/api/inventory/receive", new
        {
            productId, warehouseId = whId, quantity = 10, reason = "Initial COD test stock"
        });
        rcvRes.EnsureSuccessStatusCode();

        // Add item to customer cart
        using var cartAdd = await customerClient.PostAsJsonAsync("/api/cart/items", new { productId, quantity = 2 });
        cartAdd.EnsureSuccessStatusCode();

        var address = new
        {
            recipientName = "Amira COD",
            line1 = "10 Nile Ave",
            line2 = (string?)null,
            city = "Cairo",
            stateOrProvince = "Cairo",
            postalCode = "11511",
            country = "Egypt",
            phone = "+201000000000"
        };

        // 1. Invalid payment method is rejected with 400 Bad Request
        using var badMethodReq = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress = address,
                billingAddress = (object?)null,
                shippingMethodCode = "standard",
                paymentMethod = "bitcoin"
            })
        };
        badMethodReq.Headers.Add("Idempotency-Key", "idem-cod-invalid");
        using var badMethodRes = await customerClient.SendAsync(badMethodReq);
        Assert.Equal(HttpStatusCode.BadRequest, badMethodRes.StatusCode);

        // 2. Place COD order (even if client injects bogus paymentStatus/total fields, backend ignores them and sets Pending)
        using var placeCodReq = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress = address,
                billingAddress = (object?)null,
                shippingMethodCode = "standard",
                paymentMethod = "cashOnDelivery",
                paymentStatus = "captured",
                totalAmount = 1.00m
            })
        };
        placeCodReq.Headers.Add("Idempotency-Key", "idem-cod-valid-1");
        using var placeCodRes = await customerClient.SendAsync(placeCodReq);
        Assert.Equal(HttpStatusCode.Created, placeCodRes.StatusCode);

        var placedJson = await placeCodRes.Content.ReadFromJsonAsync<JsonElement>();
        var codOrderId = placedJson.GetProperty("order").GetProperty("id").GetGuid();
        Assert.Equal("cashOnDelivery", placedJson.GetProperty("order").GetProperty("paymentMethod").GetString());
        Assert.Equal("pendingPayment", placedJson.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal("pending", placedJson.GetProperty("order").GetProperty("paymentStatus").GetString());
        Assert.Equal("cash_on_delivery", placedJson.GetProperty("payment").GetProperty("provider").GetString());
        Assert.Equal("cashOnDelivery", placedJson.GetProperty("payment").GetProperty("paymentMethod").GetString());
        Assert.True(placedJson.GetProperty("payment").GetProperty("checkoutUrl").ValueKind == JsonValueKind.Null);
        Assert.True(placedJson.GetProperty("payment").GetProperty("sessionId").ValueKind == JsonValueKind.Null);

        // 3. COD order must NOT enter Stripe Checkout Session creation
        using var stripeSessionAttempt = await customerClient.PostAsync($"/api/payments/orders/{codOrderId:D}/checkout-session", null);
        Assert.Equal(HttpStatusCode.Conflict, stripeSessionAttempt.StatusCode);
        var stripeErrBody = await stripeSessionAttempt.Content.ReadAsStringAsync();
        Assert.Contains("payments.cod_stripe_not_allowed", stripeErrBody);

        // 4. Customer and read-only staff CANNOT confirm cash collection
        using var customerConfirmAttempt = await customerClient.PostAsJsonAsync($"/api/admin/orders/{codOrderId:D}/confirm-cod-payment", new { notes = "self-paid" });
        Assert.True(customerConfirmAttempt.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        using var analystConfirmAttempt = await analyticsClient.PostAsJsonAsync($"/api/admin/orders/{codOrderId:D}/confirm-cod-payment", new { notes = "analyst" });
        Assert.Equal(HttpStatusCode.Forbidden, analystConfirmAttempt.StatusCode);

        // 5. Confirming cash BEFORE delivery is rejected with 409 Conflict
        using var earlyConfirm = await orderMgrClient.PostAsJsonAsync($"/api/admin/orders/{codOrderId:D}/confirm-cod-payment", new { notes = "too early" });
        Assert.Equal(HttpStatusCode.Conflict, earlyConfirm.StatusCode);

        // 6. Staff processes, dispatches, and delivers COD order while PaymentStatus remains Pending throughout
        var detail = await orderMgrClient.GetFromJsonAsync<AdminOrderDetailDto>($"/api/admin/orders/{codOrderId:D}", JsonOptions);
        Assert.Equal(PaymentMethod.CashOnDelivery, detail!.PaymentMethod);
        Assert.Contains("process", detail.PermittedActions);
        Assert.DoesNotContain("confirm_cod_payment", detail.PermittedActions);
        Assert.DoesNotContain("refund", detail.PermittedActions);

        using var procRes = await orderMgrClient.PostAsync($"/api/admin/orders/{codOrderId:D}/process", null);
        procRes.EnsureSuccessStatusCode();
        var procDetail = await procRes.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions);
        Assert.Equal(OrderStatus.Processing, procDetail!.Status);
        Assert.Equal(PaymentStatus.Pending, procDetail.PaymentStatus);

        var shipment = Assert.Single(procDetail.Shipments);
        using var dispRes = await orderMgrClient.PostAsJsonAsync(
            $"/api/admin/orders/{codOrderId:D}/shipments/{shipment.Id:D}/dispatch",
            new { carrier = "LocalCourier", trackingNumber = "COD-TRK-001" });
        dispRes.EnsureSuccessStatusCode();
        var dispDetail = await dispRes.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions);
        Assert.Equal(OrderStatus.Shipped, dispDetail!.Status);
        Assert.Equal(PaymentStatus.Pending, dispDetail.PaymentStatus);

        using var delivRes = await orderMgrClient.PostAsync(
            $"/api/admin/orders/{codOrderId:D}/shipments/{shipment.Id:D}/deliver", null);
        delivRes.EnsureSuccessStatusCode();
        var delivDetail = await delivRes.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions);
        Assert.Equal(OrderStatus.Delivered, delivDetail!.Status);
        Assert.Equal(PaymentStatus.Pending, delivDetail.PaymentStatus);
        Assert.Contains("confirm_cod_payment", delivDetail.PermittedActions);

        // 7. Authorized OrderManager confirms cash collection -> PaymentStatus becomes Captured & ledger records Capture
        using var confirmRes = await orderMgrClient.PostAsJsonAsync(
            $"/api/admin/orders/{codOrderId:D}/confirm-cod-payment",
            new { notes = "Collected cash receipt #8841" });
        confirmRes.EnsureSuccessStatusCode();
        var paidDetail = await confirmRes.Content.ReadFromJsonAsync<AdminOrderDetailDto>(JsonOptions);
        Assert.Equal(OrderStatus.Delivered, paidDetail!.Status);
        Assert.Equal(PaymentStatus.Captured, paidDetail.PaymentStatus);
        Assert.NotNull(paidDetail.PaidAt);
        Assert.DoesNotContain("confirm_cod_payment", paidDetail.PermittedActions);

        var ledger = await orderMgrClient.GetFromJsonAsync<OrderPaymentLedgerDto>($"/api/admin/payments/orders/{codOrderId:D}", JsonOptions);
        Assert.Equal("cash_on_delivery", ledger!.Provider);
        Assert.Equal("CashOnDelivery", ledger.PaymentMethod);
        Assert.Equal("Succeeded", ledger.Status);
        Assert.Equal(paidDetail.TotalAmount, ledger.ConfirmedCapturedAmount);
        Assert.Contains(ledger.Transactions, t => t.TransactionType == "Capture" && t.Provider == "cash_on_delivery");

        // 8. Duplicate cash confirmation is rejected with 409 Conflict
        using var dupConfirmRes = await orderMgrClient.PostAsJsonAsync(
            $"/api/admin/orders/{codOrderId:D}/confirm-cod-payment",
            new { notes = "Duplicate" });
        Assert.Equal(HttpStatusCode.Conflict, dupConfirmRes.StatusCode);
        Assert.Contains("orders.payment_already_confirmed", await dupConfirmRes.Content.ReadAsStringAsync());

        // 9. Cancelled COD order: stock is restocked, local payment cancelled, cash confirmation rejected
        using var cartAdd2 = await customerClient.PostAsJsonAsync("/api/cart/items", new { productId, quantity = 1 });
        cartAdd2.EnsureSuccessStatusCode();

        using var placeCod2Req = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress = address,
                billingAddress = (object?)null,
                shippingMethodCode = "standard",
                paymentMethod = "cashOnDelivery"
            })
        };
        placeCod2Req.Headers.Add("Idempotency-Key", "idem-cod-cancel-2");
        using var placeCod2Res = await customerClient.SendAsync(placeCod2Req);
        Assert.Equal(HttpStatusCode.Created, placeCod2Res.StatusCode);
        var cancelOrderId = (await placeCod2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("order").GetProperty("id").GetGuid();

        using var cancelRes = await customerClient.PostAsJsonAsync($"/api/orders/{cancelOrderId:D}/cancel", new { reason = "Changed my mind" });
        cancelRes.EnsureSuccessStatusCode();
        var cancelledJson = await cancelRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", cancelledJson.GetProperty("status").GetString());
        Assert.Equal("cancelled", cancelledJson.GetProperty("paymentStatus").GetString());

        using var confirmCancelledRes = await orderMgrClient.PostAsJsonAsync(
            $"/api/admin/orders/{cancelOrderId:D}/confirm-cod-payment", new { notes = "Should fail" });
        Assert.Equal(HttpStatusCode.Conflict, confirmCancelledRes.StatusCode);

        var cancelledLedger = await orderMgrClient.GetFromJsonAsync<OrderPaymentLedgerDto>($"/api/admin/payments/orders/{cancelOrderId:D}", JsonOptions);
        Assert.Equal("Cancelled", cancelledLedger!.Status);

        // 10. Verify default checkout (omitted paymentMethod) remains Stripe (routes to Stripe gateway, never COD)
        using var cartAdd3 = await customerClient.PostAsJsonAsync("/api/cart/items", new { productId, quantity = 1 });
        cartAdd3.EnsureSuccessStatusCode();
        using var placeDefaultReq = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/place-order")
        {
            Content = JsonContent.Create(new
            {
                shippingAddress = address,
                billingAddress = (object?)null,
                shippingMethodCode = "standard"
            })
        };
        placeDefaultReq.Headers.Add("Idempotency-Key", "idem-default-stripe-3");
        using var placeDefaultRes = await customerClient.SendAsync(placeDefaultReq);
        if (placeDefaultRes.StatusCode == HttpStatusCode.Created)
        {
            var defaultJson = await placeDefaultRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("stripe", defaultJson.GetProperty("order").GetProperty("paymentMethod").GetString());
        }
        else
        {
            // When Stripe API key is unconfigured in AdminApiTestFactory, default checkout attempts Stripe (503) rather than COD.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, placeDefaultRes.StatusCode);
            await using var scope = factory.Services.CreateAsyncScope();
            var ordersDb = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            var latestOrder = await ordersDb.Orders.AsNoTracking()
                .SingleAsync(o => o.Id != OrderId.From(codOrderId) && o.Id != OrderId.From(cancelOrderId));
            Assert.Equal(PaymentMethod.Stripe, latestOrder.PaymentMethod);
            Assert.Equal(OrderStatus.PaymentFailed, latestOrder.Status);
        }
    }
}
