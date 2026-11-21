using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Net.Http.Headers;
using NorthStar.Api.Common;
using NorthStar.Application.Catalog.Products.Commands;

namespace NorthStar.Api.Catalog.Http;

/// <summary>Checks the HTTP precondition before MVC binds a mutation's request body.</summary>
public sealed class ProductVersionAttribute : ProductEtagAttribute, IAsyncResourceFilter
{
    private static readonly object VersionKey = new();

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var values = context.HttpContext.Request.Headers.IfMatch;
        if (values.Count == 0 || values.Count == 1 && string.IsNullOrWhiteSpace(values[0]))
        {
            context.Result = ApiHttpErrors.Response(context.HttpContext, StatusCodes.Status428PreconditionRequired,
                [new("http.if_match_required", "If-Match is required for this operation.", "If-Match")]);
            return;
        }

        if (values.Count != 1 || !EntityTagHeaderValue.TryParse(values[0], out var tag) ||
            tag.IsWeak || tag.Tag == "*" || tag.Tag.Value is not { Length: >= 2 } text ||
            !ProductInput.ValidVersion(text[1..^1]))
        {
            context.Result = ApiHttpErrors.Response(context.HttpContext, StatusCodes.Status400BadRequest,
                [new("http.invalid_if_match", "If-Match must contain one quoted strong ETag with an 8-byte Base64 product version.", "If-Match")]);
            return;
        }

        context.HttpContext.Items[VersionKey] = text[1..^1];
        await next();
    }

    internal static string GetVersion(HttpContext context) =>
        context.Items[VersionKey] as string
        ?? throw new InvalidOperationException("The action requires ProductVersionAttribute.");
}
