using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Categories;
using NorthStar.Application.Common.Security;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Infrastructure.Admin.Auditing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace NorthStar.Admin.Tests;

public sealed class CatalogAndInventoryAdminIntegrationTests
{
    [Fact]
    public async Task CategoryLifecycle_HierarchyVisibilityArchiveBlockersRestoreAndAudit_EnforcedEndToEnd()
    {
        await using var factory = new AdminApiTestFactory();
        await factory.InitializeDatabaseAsync();

        var (client, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "catalog.mgr@northstar.test", "Catalog Manager", StaffRoles.ProductManager);
        var publicClient = factory.CreateClient();

        // 1. Create visible root category
        using var createRoot = await client.PostAsJsonAsync("/api/catalog/admin/categories", new
        {
            name = "Outerwear",
            isVisible = true,
            imageUrl = "https://cdn.northstar.test/cats/outerwear.jpg"
        });
        Assert.Equal(HttpStatusCode.Created, createRoot.StatusCode);
        var root = (await createRoot.Content.ReadFromJsonAsync<AdminCategorySummaryDto>())!;
        Assert.True(root.IsVisible);
        Assert.False(root.IsArchived);
        Assert.False(string.IsNullOrWhiteSpace(root.Version));

        // 2. Create hidden child category under root
        using var createChild = await client.PostAsJsonAsync("/api/catalog/admin/categories", new
        {
            name = "Winter Parkas",
            parentCategoryId = root.Id,
            isVisible = false
        });
        Assert.Equal(HttpStatusCode.Created, createChild.StatusCode);
        var child = (await createChild.Content.ReadFromJsonAsync<AdminCategorySummaryDto>())!;
        Assert.Equal(root.Id, child.ParentCategoryId);
        Assert.False(child.IsVisible);

        // 3. Public catalog categories MUST include visible root and exclude hidden child
        using var publicCats = await publicClient.GetAsync("/api/catalog/categories");
        publicCats.EnsureSuccessStatusCode();
        var publicBody = await publicCats.Content.ReadAsStringAsync();
        Assert.Contains("Outerwear", publicBody);
        Assert.DoesNotContain("Winter Parkas", publicBody);

        // 4. Attempting to reparent root under its own descendant MUST fail (cycle prevention)
        using var cycleReq = new HttpRequestMessage(HttpMethod.Put, $"/api/catalog/admin/categories/{root.Id:D}")
        {
            Content = JsonContent.Create(new
            {
                name = "Outerwear",
                parentCategoryId = child.Id,
                isVisible = true
            })
        };
        cycleReq.Headers.TryAddWithoutValidation("If-Match", $"\"{root.Version}\"");
        using var cycleRes = await client.SendAsync(cycleReq);
        Assert.Equal(HttpStatusCode.Conflict, cycleRes.StatusCode);

        // 5. Archiving root while active child exists MUST be blocked with 409
        using var archiveRootBlockedReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/categories/{root.Id:D}/archive");
        archiveRootBlockedReq.Headers.TryAddWithoutValidation("If-Match", $"\"{root.Version}\"");
        using var archiveRootBlocked = await client.SendAsync(archiveRootBlockedReq);
        Assert.Equal(HttpStatusCode.Conflict, archiveRootBlocked.StatusCode);
        var blockerText = await archiveRootBlocked.Content.ReadAsStringAsync();
        Assert.Contains("catalog.category_archive_blocked", blockerText);

        // 6. Archive child succeeds
        using var archiveChildReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/categories/{child.Id:D}/archive");
        archiveChildReq.Headers.TryAddWithoutValidation("If-Match", $"\"{child.Version}\"");
        using var archiveChildRes = await client.SendAsync(archiveChildReq);
        archiveChildRes.EnsureSuccessStatusCode();
        var archivedChild = (await archiveChildRes.Content.ReadFromJsonAsync<AdminCategorySummaryDto>())!;
        Assert.True(archivedChild.IsArchived);
        Assert.False(archivedChild.IsVisible);

        // 7. Stale ETag on child MUST return 412 PreconditionFailed
        using var staleRestoreReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/categories/{child.Id:D}/restore")
        {
            Content = JsonContent.Create(new { clearParent = false })
        };
        staleRestoreReq.Headers.TryAddWithoutValidation("If-Match", $"\"{child.Version}\"");
        using var staleRestoreRes = await client.SendAsync(staleRestoreReq);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleRestoreRes.StatusCode);

        // 8. Archive root now succeeds (no active children left)
        using var getRootAfter = await client.GetAsync($"/api/catalog/admin/categories/{root.Id:D}");
        getRootAfter.EnsureSuccessStatusCode();
        var rootDetail = (await getRootAfter.Content.ReadFromJsonAsync<AdminCategoryDetailDto>())!;
        using var archiveRootReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/categories/{root.Id:D}/archive");
        archiveRootReq.Headers.TryAddWithoutValidation("If-Match", $"\"{rootDetail.Category.Version}\"");
        using var archiveRootRes = await client.SendAsync(archiveRootReq);
        archiveRootRes.EnsureSuccessStatusCode();

        // 9. Restoring child whose parent is archived MUST fail unless reparented or cleared to root
        using var restoreUnderArchivedReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/categories/{child.Id:D}/restore")
        {
            Content = JsonContent.Create(new { clearParent = false })
        };
        restoreUnderArchivedReq.Headers.TryAddWithoutValidation("If-Match", $"\"{archivedChild.Version}\"");
        using var restoreBlocked = await client.SendAsync(restoreUnderArchivedReq);
        Assert.Equal(HttpStatusCode.Conflict, restoreBlocked.StatusCode);

        // 10. Restore child as root -> succeeds and comes back HIDDEN
        using var restoreAsRootReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/categories/{child.Id:D}/restore")
        {
            Content = JsonContent.Create(new { clearParent = true })
        };
        restoreAsRootReq.Headers.TryAddWithoutValidation("If-Match", $"\"{archivedChild.Version}\"");
        using var restoreOk = await client.SendAsync(restoreAsRootReq);
        restoreOk.EnsureSuccessStatusCode();
        var restored = (await restoreOk.Content.ReadFromJsonAsync<AdminCategorySummaryDto>())!;
        Assert.False(restored.IsArchived);
        Assert.False(restored.IsVisible);
        Assert.Null(restored.ParentCategoryId);

        // 11. Durable audit entries recorded
        await using var scope = factory.Services.CreateAsyncScope();
        var auditDb = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        var actions = await auditDb.AuditEvents.Select(e => e.Action).ToListAsync();
        Assert.Contains("catalog.category_created", actions);
        Assert.Contains("catalog.category_archived", actions);
        Assert.Contains("catalog.category_restored", actions);
    }

    [Fact]
    public async Task Inventory_IdempotencyAlertsReconciliationAndReturnRestock_EnforcedEndToEnd()
    {
        await using var factory = new AdminApiTestFactory();
        await factory.InitializeDatabaseAsync();

        var (adminClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "ops.super@northstar.test", "Ops Admin", StaffRoles.SuperAdmin);

        // Create brand, category, and product with variant
        using var brandRes = await adminClient.PostAsJsonAsync("/api/catalog/admin/brands", new { name = "NorthStar Co" });
        brandRes.EnsureSuccessStatusCode();
        var brand = await brandRes.Content.ReadFromJsonAsync<LookupResponse>();

        using var catRes = await adminClient.PostAsJsonAsync("/api/catalog/admin/categories", new { name = "Tees", isVisible = true });
        catRes.EnsureSuccessStatusCode();
        var cat = await catRes.Content.ReadFromJsonAsync<AdminCategorySummaryDto>();

        using var prodRes = await adminClient.PostAsJsonAsync("/api/catalog/admin/products", new
        {
            name = "Essential Tee",
            description = "Heavy cotton tee",
            sku = "NS-TEE-001",
            basePrice = 35.00m,
            brandId = brand!.Id,
            categoryId = cat!.Id
        });
        prodRes.EnsureSuccessStatusCode();
        var prodJson = await prodRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var productId = prodJson.GetProperty("productId").GetGuid();

        // Create variant with legacy stock 12
        var prodEtag = prodRes.Headers.ETag!.Tag;
        using var varReq = new HttpRequestMessage(HttpMethod.Post, $"/api/catalog/admin/products/{productId:D}/variants")
        {
            Content = JsonContent.Create(new
            {
                variantSKU = "NS-TEE-001-M-BLK",
                size = "M",
                color = "Black",
                stockQuantity = 12
            })
        };
        varReq.Headers.TryAddWithoutValidation("If-Match", prodEtag);
        using var varRes = await adminClient.SendAsync(varReq);
        varRes.EnsureSuccessStatusCode();
        using var detailRes = await adminClient.GetAsync($"/api/catalog/admin/products/{productId:D}");
        detailRes.EnsureSuccessStatusCode();
        var detailJson = await detailRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var variantId = detailJson.GetProperty("variants")[0].GetProperty("id").GetGuid();

        // Create warehouse
        using var whRes = await adminClient.PostAsJsonAsync("/api/warehouses", new
        {
            code = "WH-EAST",
            name = "East Fulfillment Center",
            addressLine = "100 Commerce Way",
            city = "Newark",
            stateOrProvince = "NJ",
            postalCode = "07102",
            country = "US"
        });
        whRes.EnsureSuccessStatusCode();
        var whJson = await whRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var warehouseId = whJson.GetProperty("id").GetGuid();

        // Before reconciliation, SKU should show as Unmapped in alerts summary & reconciliation preview
        using var alertsBeforeRes = await adminClient.GetAsync("/api/inventory/alerts/summary");
        alertsBeforeRes.EnsureSuccessStatusCode();
        var alertsBefore = (await alertsBeforeRes.Content.ReadFromJsonAsync<InventoryAlertsSummaryDto>())!;
        Assert.Equal(1, alertsBefore.UnmappedSkuCount);

        using var previewRes = await adminClient.GetAsync($"/api/inventory/reconciliation/preview?targetWarehouseId={warehouseId:D}");
        previewRes.EnsureSuccessStatusCode();
        var preview = (await previewRes.Content.ReadFromJsonAsync<InventoryReconciliationPreviewDto>())!;
        Assert.Equal(1, preview.UnmappedCount);
        Assert.Single(preview.Rows);
        Assert.Equal(12, preview.Rows[0].ProposedOpeningAdjustment);

        // Apply reconciliation twice with same batchId -> second call skips all rows!
        var batchId = Guid.NewGuid();
        using var apply1Res = await adminClient.PostAsJsonAsync("/api/inventory/reconciliation/apply", new { batchId, targetWarehouseId = warehouseId });
        apply1Res.EnsureSuccessStatusCode();
        var apply1 = (await apply1Res.Content.ReadFromJsonAsync<InventoryReconciliationApplyResultDto>())!;
        Assert.Equal(1, apply1.AppliedCount);
        Assert.Equal(0, apply1.SkippedAlreadyAppliedCount);

        using var apply2Res = await adminClient.PostAsJsonAsync("/api/inventory/reconciliation/apply", new { batchId, targetWarehouseId = warehouseId });
        apply2Res.EnsureSuccessStatusCode();
        var apply2 = (await apply2Res.Content.ReadFromJsonAsync<InventoryReconciliationApplyResultDto>())!;
        Assert.Equal(0, apply2.AppliedCount);
        Assert.Equal(1, apply2.SkippedAlreadyAppliedCount);

        // Receive stock with Idempotency-Key twice -> quantity MUST only increase once (12 + 5 = 17)
        var idemKey = $"rcv-{Guid.NewGuid():N}";
        for (var i = 0; i < 2; i++)
        {
            using var rcvReq = new HttpRequestMessage(HttpMethod.Post, "/api/inventory/receive")
            {
                Content = JsonContent.Create(new
                {
                    productId,
                    productVariantId = variantId,
                    warehouseId,
                    quantity = 5,
                    reason = "PO-2026-100"
                })
            };
            rcvReq.Headers.TryAddWithoutValidation("Idempotency-Key", idemKey);
            using var rcvRes = await adminClient.SendAsync(rcvReq);
            rcvRes.EnsureSuccessStatusCode();
        }

        using var stockRes = await adminClient.GetAsync($"/api/inventory/{productId:D}?productVariantId={variantId:D}");
        stockRes.EnsureSuccessStatusCode();
        var stock = (await stockRes.Content.ReadFromJsonAsync<ProductInventoryDto>())!;
        Assert.Equal(17, stock.TotalOnHand);
        Assert.Equal(17, stock.TotalAvailable);

        using var availRes = await adminClient.GetAsync($"/api/inventory/{productId:D}/availability");
        availRes.EnsureSuccessStatusCode();
        var avail = (await availRes.Content.ReadFromJsonAsync<ProductAvailabilityDto>())!;
        Assert.Equal(17, avail.Variants.Single(v => v.ProductVariantId == variantId).TotalAvailable);

        // Test IInventoryReturnService sellable restock idempotency
        await using var scope = factory.Services.CreateAsyncScope();
        var returnSvc = scope.ServiceProvider.GetRequiredService<IInventoryReturnService>();
        var returnOpId = Guid.NewGuid();
        var r1 = await returnSvc.RestockReturnedLineAsync(new RestockReturnLineRequest(
            returnOpId, Guid.NewGuid(), productId, variantId, warehouseId, 3, "Returned unopened", "staff-1"));
        Assert.True(r1.IsSuccess);
        Assert.False(r1.Value.AlreadyApplied);
        Assert.Equal(20, r1.Value.OnHandAfter);

        var r2 = await returnSvc.RestockReturnedLineAsync(new RestockReturnLineRequest(
            returnOpId, Guid.NewGuid(), productId, variantId, warehouseId, 3, "Returned unopened", "staff-1"));
        Assert.True(r2.IsSuccess);
        Assert.True(r2.Value.AlreadyApplied);
        Assert.Equal(20, r2.Value.OnHandAfter);
    }

    private sealed record LookupResponse(Guid Id, string Name);
}
