using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Api.Catalog.Http;

[ApiController]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public abstract class CatalogController : ControllerBase
{
    protected string ExpectedVersion => ProductVersionAttribute.GetVersion(HttpContext);

    protected IActionResult Respond<T>(Result<T> result, Func<T, string>? version = null)
    {
        if (!result.IsSuccess)
        {
            var errors = result.Errors.Select(error => error.Field == nameof(ExpectedVersion) ? error with { Field = "If-Match" } : error).ToArray();
            var conflictStatus = errors.Any(error => error.Code == "catalog.concurrency")
                ? StatusCodes.Status412PreconditionFailed : StatusCodes.Status409Conflict;
            return ApiHttpErrors.FromApplication(HttpContext, errors, conflictStatus);
        }
        if (version is not null) SetEtag(version(result.Value));
        return Ok(result.Value);
    }

    protected IActionResult Mutation(Result<ProductMutationResult> result) => Respond(result, value => value.Version);

    protected void SetEtag(string version) => Response.Headers.ETag = $"\"{version}\"";
}
