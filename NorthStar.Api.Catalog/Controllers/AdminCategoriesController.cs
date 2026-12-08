using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Catalog.Http;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Categories;

namespace NorthStar.Api.Catalog.Controllers;

public sealed record CreateAdminCategoryRequest(
    [Required, MaxLength(200)] string Name,
    Guid? ParentCategoryId = null,
    [MaxLength(2048)] string? ImageUrl = null,
    bool IsVisible = true);

public sealed record UpdateAdminCategoryRequest(
    [Required, MaxLength(200)] string Name,
    Guid? ParentCategoryId = null,
    [MaxLength(2048)] string? ImageUrl = null,
    bool IsVisible = true);

public sealed record CategoryVisibilityRequest(bool IsVisible);

public sealed record RestoreCategoryRequest(Guid? NewParentCategoryId = null, bool ClearParent = false);

[Route("api/catalog/admin/categories")]
[Authorize(Policy = AuthPolicies.CatalogRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminCategoriesController(ICategoryAdminService categories) : CatalogController
{
    private CategoryActorContext CurrentActor => new(
        User.FindFirstValue(AuthPolicies.SubjectClaim) ?? "unknown",
        User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim),
        User.FindFirstValue(AuthPolicies.SessionIdClaim));

    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AdminCategorySummaryDto>>(200)]
    public async Task<IActionResult> List(
        [FromQuery] string? search = null,
        [FromQuery] bool includeArchived = true,
        [FromQuery] bool? isVisible = null,
        CancellationToken cancellationToken = default) =>
        Ok(await categories.ListAsync(search, includeArchived, isVisible, cancellationToken));

    [HttpGet("{categoryId:guid}")]
    [ProductEtag]
    [ProducesResponseType<AdminCategoryDetailDto>(200)]
    public async Task<IActionResult> GetById(Guid categoryId, CancellationToken cancellationToken)
    {
        var detail = await categories.GetByIdAsync(categoryId, cancellationToken);
        if (detail is null)
            return ApiHttpErrors.Response(HttpContext, 404, [new ApiError("catalog.category_not_found", "Category was not found.")]);

        if (!string.IsNullOrWhiteSpace(detail.Category.Version))
            SetEtag(detail.Category.Version);
        return Ok(detail);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost]
    [ProductEtag]
    [ProducesResponseType<AdminCategorySummaryDto>(201)]
    public async Task<IActionResult> Create([FromBody] CreateAdminCategoryRequest request, CancellationToken cancellationToken)
    {
        var result = await categories.CreateAsync(
            new CreateAdminCategoryCommand(request.Name, request.ParentCategoryId, request.ImageUrl, request.IsVisible, CurrentActor),
            cancellationToken);
        if (!result.IsSuccess) return Respond(result);
        if (!string.IsNullOrWhiteSpace(result.Value.Version))
            SetEtag(result.Value.Version);
        return Created($"/api/catalog/admin/categories/{result.Value.Id:D}", result.Value);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPut("{categoryId:guid}")]
    [ProductVersion]
    [ProducesResponseType<AdminCategorySummaryDto>(200)]
    public async Task<IActionResult> Update(
        Guid categoryId,
        [FromBody] UpdateAdminCategoryRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch,
        CancellationToken cancellationToken)
    {
        var result = await categories.UpdateAsync(
            new UpdateAdminCategoryCommand(categoryId, ExpectedVersion, request.Name, request.ParentCategoryId, request.ImageUrl, request.IsVisible, CurrentActor),
            cancellationToken);
        return RespondCategory(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPut("{categoryId:guid}/visibility")]
    [ProductVersion]
    [ProducesResponseType<AdminCategorySummaryDto>(200)]
    public async Task<IActionResult> SetVisibility(
        Guid categoryId,
        [FromBody] CategoryVisibilityRequest request,
        [FromHeader(Name = "If-Match"), Required] string ifMatch,
        CancellationToken cancellationToken)
    {
        var result = await categories.SetVisibilityAsync(
            new SetCategoryVisibilityCommand(categoryId, ExpectedVersion, request.IsVisible, CurrentActor),
            cancellationToken);
        return RespondCategory(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost("{categoryId:guid}/archive")]
    [ProductVersion]
    [ProducesResponseType<AdminCategorySummaryDto>(200)]
    public async Task<IActionResult> Archive(
        Guid categoryId,
        [FromHeader(Name = "If-Match"), Required] string ifMatch,
        CancellationToken cancellationToken)
    {
        var result = await categories.ArchiveAsync(
            new ArchiveCategoryCommand(categoryId, ExpectedVersion, CurrentActor),
            cancellationToken);
        return RespondCategory(result);
    }

    [Authorize(Policy = AuthPolicies.CatalogManage)]
    [HttpPost("{categoryId:guid}/restore")]
    [ProductVersion]
    [ProducesResponseType<AdminCategorySummaryDto>(200)]
    public async Task<IActionResult> Restore(
        Guid categoryId,
        [FromHeader(Name = "If-Match"), Required] string ifMatch,
        [FromBody] RestoreCategoryRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var result = await categories.RestoreAsync(
            new RestoreCategoryCommand(categoryId, ExpectedVersion, request?.NewParentCategoryId, request?.ClearParent ?? false, CurrentActor),
            cancellationToken);
        return RespondCategory(result);
    }

    private IActionResult RespondCategory(NorthStar.Application.Common.Result<AdminCategorySummaryDto> result)
    {
        if (!result.IsSuccess) return Respond(result);
        if (!string.IsNullOrWhiteSpace(result.Value.Version))
            SetEtag(result.Value.Version);
        return Ok(result.Value);
    }
}
