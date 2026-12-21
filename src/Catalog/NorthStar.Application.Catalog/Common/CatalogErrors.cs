namespace NorthStar.Application.Catalog.Common;

internal static class CatalogErrors
{
    internal static Error NotFound(string resource) =>
        new("catalog.not_found", $"{resource} was not found.", ErrorKind.NotFound);
}
