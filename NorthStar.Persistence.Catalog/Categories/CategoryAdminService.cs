using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Categories;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Categories;

internal sealed class CategoryAdminService(
    CatalogDbContext db,
    IAuditWriter? auditWriter = null,
    TimeProvider? timeProvider = null,
    ICatalogCacheInvalidator? cacheInvalidator = null,
    IProductSearchSynchronizer? searchSynchronizer = null,
    IProductSearchSource? searchSource = null) : ICategoryAdminService
{
    private readonly IAuditWriter _auditWriter = auditWriter ?? NullAuditWriter.Instance;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ICatalogCacheInvalidator _cacheInvalidator = cacheInvalidator ?? NullCatalogCacheInvalidator.Instance;
    private readonly IProductSearchSynchronizer _searchSynchronizer = searchSynchronizer ?? NullProductSearchSynchronizer.Instance;
    public async Task<IReadOnlyList<AdminCategorySummaryDto>> ListAsync(
        string? search = null,
        bool includeArchived = true,
        bool? isVisible = null,
        CancellationToken cancellationToken = default)
    {
        var raw = await db.Categories.AsNoTracking()
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.ParentCategoryId,
                c.ImageUrl,
                c.IsVisible,
                c.IsArchived,
                c.IsActive,
                c.ArchivedAt,
                c.CreatedAt,
                c.UpdatedAt,
                RowVersion = EF.Property<byte[]>(c, "RowVersion")
            })
            .ToListAsync(cancellationToken);

        var all = raw
            .Select(c => new
            {
                Id = c.Id.Value,
                Name = c.Name.Value,
                ParentId = c.ParentCategoryId.HasValue ? (Guid?)c.ParentCategoryId.Value.Value : null,
                ImageUrl = c.ImageUrl.HasValue ? c.ImageUrl.Value.Value : null,
                c.IsVisible,
                c.IsArchived,
                c.IsActive,
                c.ArchivedAt,
                c.CreatedAt,
                c.UpdatedAt,
                c.RowVersion
            })
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Id)
            .ToList();

        var productCounts = await db.ProductRows.AsNoTracking()
            .Where(p => p.CategoryId != null)
            .GroupBy(p => p.CategoryId!.Value)
            .Select(g => new
            {
                CategoryId = g.Key,
                Total = g.Count(),
                Active = g.Count(p => p.IsActive)
            })
            .ToDictionaryAsync(x => x.CategoryId, cancellationToken);

        var namesById = all.ToDictionary(c => c.Id, c => c.Name);
        var childGroups = all.Where(c => c.ParentId.HasValue).GroupBy(c => c.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        IEnumerable<AdminCategorySummaryDto> projected = all.Select(c =>
        {
            childGroups.TryGetValue(c.Id, out var kids);
            productCounts.TryGetValue(c.Id, out var counts);
            return new AdminCategorySummaryDto(
                c.Id,
                c.Name,
                c.ParentId,
                c.ParentId.HasValue && namesById.TryGetValue(c.ParentId.Value, out var pName) ? pName : null,
                c.ImageUrl,
                c.IsVisible,
                c.IsArchived,
                c.IsActive,
                c.ArchivedAt.HasValue ? DateTime.SpecifyKind(c.ArchivedAt.Value, DateTimeKind.Utc) : null,
                kids?.Count(k => !k.IsArchived) ?? 0,
                counts?.Active ?? 0,
                counts?.Total ?? 0,
                c.RowVersion is { Length: > 0 } rv ? Convert.ToBase64String(rv) : string.Empty,
                DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc),
                c.UpdatedAt.HasValue ? DateTime.SpecifyKind(c.UpdatedAt.Value, DateTimeKind.Utc) : null);
        });

        if (!includeArchived)
            projected = projected.Where(c => !c.IsArchived);
        if (isVisible.HasValue)
            projected = projected.Where(c => c.IsVisible == isVisible.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            projected = projected.Where(c =>
                c.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (c.ParentCategoryName != null && c.ParentCategoryName.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return projected.ToArray();
    }

    public async Task<AdminCategoryDetailDto?> GetByIdAsync(Guid categoryId, CancellationToken cancellationToken = default)
    {
        var all = await ListAsync(includeArchived: true, cancellationToken: cancellationToken);
        var byId = all.ToDictionary(c => c.Id);
        if (!byId.TryGetValue(categoryId, out var current))
            return null;

        var ancestors = new List<CategoryAncestorDto>();
        var visited = new HashSet<Guid> { current.Id };
        var cursor = current.ParentCategoryId;
        while (cursor.HasValue && byId.TryGetValue(cursor.Value, out var parent) && visited.Add(parent.Id))
        {
            ancestors.Add(new CategoryAncestorDto(parent.Id, parent.Name, parent.IsVisible, parent.IsArchived));
            cursor = parent.ParentCategoryId;
        }
        ancestors.Reverse();

        var children = all
            .Where(c => c.ParentCategoryId == current.Id)
            .ToArray();

        return new AdminCategoryDetailDto(current, ancestors, children);
    }

    public async Task<Result<AdminCategorySummaryDto>> CreateAsync(
        CreateAdminCategoryCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Trim().Length > CategoryName.MaxLength)
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.validation", $"Category name must be 1–{CategoryName.MaxLength} characters.", ErrorKind.Validation, "Name"));

        ProductImageUrl? imageUrl;
        try
        {
            imageUrl = string.IsNullOrWhiteSpace(command.ImageUrl) ? null : ProductImageUrl.From(command.ImageUrl);
        }
        catch (ArgumentException ex)
        {
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.validation", ex.Message, ErrorKind.Validation, "ImageUrl"));
        }

        var allTracked = await db.Categories.ToListAsync(cancellationToken);
        var byId = allTracked.ToDictionary(c => c.Id);
        Category? parent = null;
        if (command.ParentCategoryId.HasValue)
        {
            if (!byId.TryGetValue(CategoryId.From(command.ParentCategoryId.Value), out parent))
                return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_parent_not_found", "Selected parent category was not found.", ErrorKind.Validation, "ParentCategoryId"));
            if (parent.IsArchived)
                return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_parent_archived", "Cannot place a category under an archived parent.", ErrorKind.Conflict, "ParentCategoryId"));
        }

        Category category;
        try
        {
            category = Category.Create(CategoryId.New(), CategoryName.From(command.Name), parent, imageUrl, command.IsVisible);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.validation", ex.Message, ErrorKind.Validation));
        }

        db.Categories.Add(category);
        await db.SaveChangesAsync(cancellationToken);
        await _cacheInvalidator.InvalidateCategoriesAsync("CategoryCreated", cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "catalog.category_created",
            EntityType: "Category",
            EntityId: category.Id.Value.ToString("D"),
            Result: "Succeeded",
            ActorId: command.Actor.ActorId,
            ActorDisplayName: command.Actor.ActorDisplayName,
            StaffSessionId: command.Actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?>
            {
                ["name"] = category.Name.Value,
                ["parentCategoryId"] = category.ParentCategoryId?.Value.ToString("D"),
                ["isVisible"] = category.IsVisible
            }), cancellationToken);

        var summary = (await GetByIdAsync(category.Id.Value, cancellationToken))!.Category;
        return Result<AdminCategorySummaryDto>.Success(summary);
    }

    public async Task<Result<AdminCategorySummaryDto>> UpdateAsync(
        UpdateAdminCategoryCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Trim().Length > CategoryName.MaxLength)
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.validation", $"Category name must be 1–{CategoryName.MaxLength} characters.", ErrorKind.Validation, "Name"));

        ProductImageUrl? imageUrl;
        try
        {
            imageUrl = string.IsNullOrWhiteSpace(command.ImageUrl) ? null : ProductImageUrl.From(command.ImageUrl);
        }
        catch (ArgumentException ex)
        {
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.validation", ex.Message, ErrorKind.Validation, "ImageUrl"));
        }

        var allTracked = await db.Categories.ToListAsync(cancellationToken);
        var byId = allTracked.ToDictionary(c => c.Id);
        if (!byId.TryGetValue(CategoryId.From(command.CategoryId), out var category))
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_not_found", "Category was not found.", ErrorKind.NotFound));

        if (!MatchesVersion(category, command.ExpectedVersion))
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed since you opened it. Reload before saving."));

        if (category.IsArchived)
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.category_archived", "Restore this category before editing it."));

        Category? newParent = null;
        if (command.ParentCategoryId.HasValue)
        {
            if (!byId.TryGetValue(CategoryId.From(command.ParentCategoryId.Value), out newParent))
                return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_parent_not_found", "Selected parent category was not found.", ErrorKind.Validation, "ParentCategoryId"));
            if (newParent.IsArchived)
                return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.category_parent_archived", "Cannot move a category beneath an archived parent.", "ParentCategoryId"));
        }

        var before = new Dictionary<string, object?>
        {
            ["name"] = category.Name.Value,
            ["parentCategoryId"] = category.ParentCategoryId?.Value.ToString("D"),
            ["isVisible"] = category.IsVisible
        };

        try
        {
            category.ChangeName(CategoryName.From(command.Name));
            category.SetParentCategory(newParent);
            category.SetImageUrl(imageUrl);
            category.SetVisibility(command.IsVisible);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.category_hierarchy_invalid", ex.Message, "ParentCategoryId"));
        }

        ApplyExpectedVersion(category, command.ExpectedVersion);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed concurrently. Reload and try again."));
        }

        await _cacheInvalidator.InvalidateCategoriesAsync("CategoryUpdated", cancellationToken);

        var nameChanged = !string.Equals(before["name"] as string, category.Name.Value, StringComparison.Ordinal);
        var parentChanged = !string.Equals(before["parentCategoryId"] as string, category.ParentCategoryId?.Value.ToString("D"), StringComparison.Ordinal);
        if ((nameChanged || parentChanged) && searchSource is not null)
        {
            try
            {
                var affectedProductIds = await searchSource.GetActiveIdsByCategoryAsync(category.Id.Value, cancellationToken);
                foreach (var affectedId in affectedProductIds)
                {
                    await _searchSynchronizer.SyncProductAsync(affectedId, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Never fail category update if Elasticsearch or embedding synchronization is temporarily unavailable.
            }
        }

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "catalog.category_updated",
            EntityType: "Category",
            EntityId: category.Id.Value.ToString("D"),
            Result: "Succeeded",
            ActorId: command.Actor.ActorId,
            ActorDisplayName: command.Actor.ActorDisplayName,
            StaffSessionId: command.Actor.StaffSessionId,
            BeforeValues: before,
            AfterValues: new Dictionary<string, object?>
            {
                ["name"] = category.Name.Value,
                ["parentCategoryId"] = category.ParentCategoryId?.Value.ToString("D"),
                ["isVisible"] = category.IsVisible
            }), cancellationToken);

        var summary = (await GetByIdAsync(command.CategoryId, cancellationToken))!.Category;
        return Result<AdminCategorySummaryDto>.Success(summary);
    }

    public async Task<Result<AdminCategorySummaryDto>> SetVisibilityAsync(
        SetCategoryVisibilityCommand command,
        CancellationToken cancellationToken = default)
    {
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == CategoryId.From(command.CategoryId), cancellationToken);
        if (category is null)
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_not_found", "Category was not found.", ErrorKind.NotFound));

        if (!MatchesVersion(category, command.ExpectedVersion))
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed since you opened it. Reload before saving."));

        var previous = category.IsVisible;
        try
        {
            category.SetVisibility(command.IsVisible);
        }
        catch (InvalidOperationException ex)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.category_archived", ex.Message));
        }

        ApplyExpectedVersion(category, command.ExpectedVersion);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed concurrently. Reload and try again."));
        }

        await _cacheInvalidator.InvalidateCategoriesAsync("CategoryVisibilityChanged", cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "catalog.category_visibility_changed",
            EntityType: "Category",
            EntityId: category.Id.Value.ToString("D"),
            Result: "Succeeded",
            ActorId: command.Actor.ActorId,
            ActorDisplayName: command.Actor.ActorDisplayName,
            StaffSessionId: command.Actor.StaffSessionId,
            BeforeValues: new Dictionary<string, object?> { ["isVisible"] = previous },
            AfterValues: new Dictionary<string, object?> { ["isVisible"] = command.IsVisible }), cancellationToken);

        var summary = (await GetByIdAsync(command.CategoryId, cancellationToken))!.Category;
        return Result<AdminCategorySummaryDto>.Success(summary);
    }

    public async Task<Result<AdminCategorySummaryDto>> ArchiveAsync(
        ArchiveCategoryCommand command,
        CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var id = CategoryId.From(command.CategoryId);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (category is null)
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_not_found", "Category was not found.", ErrorKind.NotFound));

        if (!MatchesVersion(category, command.ExpectedVersion))
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed since you opened it. Reload before archiving."));

        var activeChildren = await db.Categories.CountAsync(c => c.ParentCategoryId == id && !c.IsArchived, cancellationToken);
        var activeProducts = await db.ProductRows.CountAsync(p => p.CategoryId == command.CategoryId && p.IsActive, cancellationToken);
        if (activeChildren > 0 || activeProducts > 0)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict(
                "catalog.category_archive_blocked",
                $"Cannot archive '{category.Name.Value}' while {activeChildren} active child categories and {activeProducts} active products remain assigned. Reparent children or reassign products first."));
        }

        category.Archive(_timeProvider.GetUtcNow().UtcDateTime);
        ApplyExpectedVersion(category, command.ExpectedVersion);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed concurrently. Reload and try again."));
        }

        await _cacheInvalidator.InvalidateCategoriesAsync("CategoryArchived", cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "catalog.category_archived",
            EntityType: "Category",
            EntityId: command.CategoryId.ToString("D"),
            Result: "Succeeded",
            ActorId: command.Actor.ActorId,
            ActorDisplayName: command.Actor.ActorDisplayName,
            StaffSessionId: command.Actor.StaffSessionId,
            BeforeValues: new Dictionary<string, object?> { ["isArchived"] = false },
            AfterValues: new Dictionary<string, object?> { ["isArchived"] = true, ["isVisible"] = false }), cancellationToken);

        var summary = (await GetByIdAsync(command.CategoryId, cancellationToken))!.Category;
        return Result<AdminCategorySummaryDto>.Success(summary);
    }

    public async Task<Result<AdminCategorySummaryDto>> RestoreAsync(
        RestoreCategoryCommand command,
        CancellationToken cancellationToken = default)
    {
        var allTracked = await db.Categories.ToListAsync(cancellationToken);
        var byId = allTracked.ToDictionary(c => c.Id);
        if (!byId.TryGetValue(CategoryId.From(command.CategoryId), out var category))
            return Result<AdminCategorySummaryDto>.Failure(new Error("catalog.category_not_found", "Category was not found.", ErrorKind.NotFound));

        if (!MatchesVersion(category, command.ExpectedVersion))
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed since you opened it. Reload before restoring."));

        Category? newParent = null;
        if (command.NewParentCategoryId.HasValue)
        {
            if (!byId.TryGetValue(CategoryId.From(command.NewParentCategoryId.Value), out newParent) || newParent.IsArchived)
            {
                return Result<AdminCategorySummaryDto>.Failure(Error.Conflict(
                    "catalog.category_parent_archived",
                    "Selected parent category is missing or archived. Choose an active parent or restore as a root category.",
                    "ParentCategoryId"));
            }
        }
        else if (!command.ClearParent && category.ParentCategoryId.HasValue)
        {
            if (!byId.TryGetValue(category.ParentCategoryId.Value, out var existingParent) || existingParent.IsArchived)
            {
                return Result<AdminCategorySummaryDto>.Failure(Error.Conflict(
                    "catalog.category_parent_archived",
                    "The current parent category is archived. Choose an active parent or restore as a root category.",
                    "ParentCategoryId"));
            }
        }

        try
        {
            category.Restore(newParent, command.ClearParent);
        }
        catch (InvalidOperationException ex)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.category_restore_invalid", ex.Message));
        }

        ApplyExpectedVersion(category, command.ExpectedVersion);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AdminCategorySummaryDto>.Failure(Error.Conflict("catalog.concurrency", "This category changed concurrently. Reload and try again."));
        }

        await _cacheInvalidator.InvalidateCategoriesAsync("CategoryRestored", cancellationToken);

        await _auditWriter.WriteAsync(new AuditEntry(
            Action: "catalog.category_restored",
            EntityType: "Category",
            EntityId: command.CategoryId.ToString("D"),
            Result: "Succeeded",
            ActorId: command.Actor.ActorId,
            ActorDisplayName: command.Actor.ActorDisplayName,
            StaffSessionId: command.Actor.StaffSessionId,
            BeforeValues: new Dictionary<string, object?> { ["isArchived"] = true },
            AfterValues: new Dictionary<string, object?> { ["isArchived"] = false, ["isVisible"] = false }), cancellationToken);

        var summary = (await GetByIdAsync(command.CategoryId, cancellationToken))!.Category;
        return Result<AdminCategorySummaryDto>.Success(summary);
    }

    private bool MatchesVersion(Category category, string expectedVersion)
    {
        if (string.IsNullOrWhiteSpace(expectedVersion)) return false;
        var current = db.Entry(category).Property<byte[]>("RowVersion").CurrentValue;
        return current is { Length: > 0 } && string.Equals(Convert.ToBase64String(current), expectedVersion.Trim(), StringComparison.Ordinal);
    }

    private void ApplyExpectedVersion(Category category, string expectedVersion)
    {
        var bytes = Convert.FromBase64String(expectedVersion.Trim());
        db.Entry(category).Property<byte[]>("RowVersion").OriginalValue = bytes;
    }
}
