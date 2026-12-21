using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using NorthStar.Application.Common;

namespace NorthStar.Api.Common;

public sealed record ApiError(string Code, string Message, string? Field = null);

public static class ApiHttpErrors
{
    public static ProblemDetails Create(HttpContext context, int status, IEnumerable<ApiError>? errors = null)
    {
        var problem = new ProblemDetails
        {
            Status = status,
            Title = ReasonPhrases.GetReasonPhrase(status),
            Type = "about:blank",
            Instance = context.Request.Path
        };
        if (errors is not null) problem.Extensions["errors"] = errors.ToArray();
        Enrich(context, problem);
        return problem;
    }

    public static void Enrich(HttpContext context, ProblemDetails problem)
    {
        problem.Status ??= context.Response.StatusCode;
        problem.Title ??= ReasonPhrases.GetReasonPhrase(problem.Status.Value);
        problem.Type ??= "about:blank";
        problem.Instance ??= context.Request.Path;
        problem.Extensions.TryAdd("traceId", Activity.Current?.Id ?? context.TraceIdentifier);
        if (context.Items.TryGetValue("NorthStar.CorrelationId", out var correlationIdObj) &&
            correlationIdObj is string correlationId &&
            !string.IsNullOrWhiteSpace(correlationId))
        {
            problem.Extensions.TryAdd("correlationId", correlationId);
        }
        problem.Extensions.TryAdd("errors", new[]
        {
            new ApiError("http." + problem.Status,
                problem.Status >= 500 ? "An unexpected error occurred." : problem.Title)
        });
    }

    public static ObjectResult Response(HttpContext context, int status, IEnumerable<ApiError> errors) =>
        new(Create(context, status, errors))
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" }
        };

    public static ObjectResult FromApplication(HttpContext context, IReadOnlyList<Error> errors,
        int conflictStatus = StatusCodes.Status409Conflict)
    {
        var status = errors.Any(error => error.Kind == ErrorKind.Validation) ? StatusCodes.Status400BadRequest
            : errors.Any(error => error.Kind == ErrorKind.Unauthorized) ? StatusCodes.Status401Unauthorized
            : errors.Any(error => error.Kind == ErrorKind.Forbidden) ? StatusCodes.Status403Forbidden
            : errors.Any(error => error.Kind == ErrorKind.NotFound) ? StatusCodes.Status404NotFound
            : errors.Any(error => error.Kind == ErrorKind.Unavailable) ? StatusCodes.Status503ServiceUnavailable
            : conflictStatus;
        if (status == StatusCodes.Status401Unauthorized)
            context.Response.Headers.WWWAuthenticate = "Bearer";
        return Response(context, status, errors.Select(error => new ApiError(error.Code, error.Message, Field(error.Field))));
    }

    public static IActionResult FromModelState(ActionContext context) =>
        Response(context.HttpContext, StatusCodes.Status400BadRequest,
            context.ModelState.SelectMany(entry => entry.Value?.Errors.Select(error =>
                new ApiError("http.binding", error.Exception is null && !string.IsNullOrWhiteSpace(error.ErrorMessage)
                    ? error.ErrorMessage : "The supplied value is invalid.", Field(entry.Key))) ?? []));

    private static string? Field(string? field)
    {
        if (string.IsNullOrEmpty(field) || field == "$") return null;
        if (field == "If-Match") return field;
        if (field.StartsWith("$.", StringComparison.Ordinal)) field = field[2..];
        return string.Join(".", field.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName));
    }
}
