using NorthStar.Application.Common;

namespace NorthStar.Application.Catalog.Categories;

public sealed record AdminCategorySummaryDto(
    Guid Id,
    string Name,
    Guid? ParentCategoryId,
    string? ParentCategoryName,
    string? ImageUrl,
    bool IsVisible,
    bool IsArchived,
    bool IsActive,
    DateTime? ArchivedAtUtc,
    int ActiveChildCount,
    int ActiveProductCount,
    int TotalProductCount,
    string Version,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record CategoryAncestorDto(Guid Id, string Name, bool IsVisible, bool IsArchived);

public sealed record AdminCategoryDetailDto(
    AdminCategorySummaryDto Category,
    IReadOnlyList<CategoryAncestorDto> Ancestors,
    IReadOnlyList<AdminCategorySummaryDto> DirectChildren);

public sealed record CategoryActorContext(string ActorId, string? ActorDisplayName, string? StaffSessionId);

public sealed record CreateAdminCategoryCommand(
    string Name,
    Guid? ParentCategoryId,
    string? ImageUrl,
    bool IsVisible,
    CategoryActorContext Actor);

public sealed record UpdateAdminCategoryCommand(
    Guid CategoryId,
    string ExpectedVersion,
    string Name,
    Guid? ParentCategoryId,
    string? ImageUrl,
    bool IsVisible,
    CategoryActorContext Actor);

public sealed record SetCategoryVisibilityCommand(
    Guid CategoryId,
    string ExpectedVersion,
    bool IsVisible,
    CategoryActorContext Actor);

public sealed record ArchiveCategoryCommand(
    Guid CategoryId,
    string ExpectedVersion,
    CategoryActorContext Actor);

public sealed record RestoreCategoryCommand(
    Guid CategoryId,
    string ExpectedVersion,
    Guid? NewParentCategoryId,
    bool ClearParent,
    CategoryActorContext Actor);

public interface ICategoryAdminService
{
    Task<IReadOnlyList<AdminCategorySummaryDto>> ListAsync(string? search = null, bool includeArchived = true, bool? isVisible = null, CancellationToken cancellationToken = default);
    Task<AdminCategoryDetailDto?> GetByIdAsync(Guid categoryId, CancellationToken cancellationToken = default);
    Task<Result<AdminCategorySummaryDto>> CreateAsync(CreateAdminCategoryCommand command, CancellationToken cancellationToken = default);
    Task<Result<AdminCategorySummaryDto>> UpdateAsync(UpdateAdminCategoryCommand command, CancellationToken cancellationToken = default);
    Task<Result<AdminCategorySummaryDto>> SetVisibilityAsync(SetCategoryVisibilityCommand command, CancellationToken cancellationToken = default);
    Task<Result<AdminCategorySummaryDto>> ArchiveAsync(ArchiveCategoryCommand command, CancellationToken cancellationToken = default);
    Task<Result<AdminCategorySummaryDto>> RestoreAsync(RestoreCategoryCommand command, CancellationToken cancellationToken = default);
}
