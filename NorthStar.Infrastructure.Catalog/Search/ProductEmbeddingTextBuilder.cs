using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

/// <summary>
/// Builds clean, normalized, structured text inputs for dense vector embedding generation,
/// computes deterministic content hashes for change detection, and validates/normalizes vectors.
/// </summary>
internal static class ProductEmbeddingTextBuilder
{
    internal const int MaxDocumentTextLength = 2000;
    internal const int MaxQueryTextLength = 400;

    /// <summary>
    /// Constructs a structured natural-language representation containing only semantically meaningful fields.
    /// Excludes volatile or exact-match operational fields (SKU, prices, stock, sizes, ratings, version, image URLs).
    /// </summary>
    public static string BuildDocumentText(ProductIndexDocument source, string? documentPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        var segments = new List<string>(5);

        var name = NormalizeText(source.Name);
        if (name.Length > 0)
            segments.Add($"Product: {name}");

        var categoryPath = BuildCategoryPath(source.ParentCategoryName, source.CategoryName);
        if (categoryPath.Length > 0)
            segments.Add($"Category: {categoryPath}");

        var brand = NormalizeText(source.BrandName);
        if (brand.Length > 0)
            segments.Add($"Brand: {brand}");

        if (source.Colors is { Count: > 0 })
        {
            var colors = source.Colors
                .Select(NormalizeText)
                .Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (colors.Length > 0)
                segments.Add($"Colors: {string.Join(", ", colors)}");
        }

        var description = NormalizeText(source.Description);
        if (description.Length > 0)
            segments.Add($"Description: {description}");

        var body = string.Join(". ", segments);
        if (!string.IsNullOrEmpty(documentPrefix))
            body = string.Concat(documentPrefix, body);

        return Truncate(body, MaxDocumentTextLength);
    }

    public static string BuildQueryText(string rawQuery, string? queryPrefix = null)
    {
        var normalized = NormalizeText(rawQuery);
        if (normalized.Length == 0)
            return string.Empty;

        var prefixed = string.IsNullOrEmpty(queryPrefix)
            ? normalized
            : string.Concat(queryPrefix, normalized);

        return Truncate(prefixed, MaxQueryTextLength);
    }

    /// <summary>
    /// Computes a deterministic SHA-256 fingerprint over the model version and canonical document text.
    /// When product updates only touch non-semantic fields (price, stock, images, rating), this hash stays identical
    /// and avoids redundant re-embedding calls.
    /// </summary>
    public static string ComputeContentHash(string modelVersionKey, string canonicalDocumentText)
    {
        var input = string.Concat(modelVersionKey.Trim().ToLowerInvariant(), "|", canonicalDocumentText);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(input), digest);
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>
    /// Normalizes text across English and Arabic: NFKC normalization, stripping Arabic tashkeel/diacritics
    /// and tatweel elongation characters, and collapsing consecutive whitespace.
    /// </summary>
    public static string NormalizeText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var nfkc = raw.Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(nfkc.Length);
        var previousWasWhitespace = true;

        foreach (var ch in nfkc)
        {
            // Strip Arabic tatweel (kashida) and tashkeel / vowel diacritics while preserving base letters.
            if (ch == '\u0640' || IsArabicDiacritic(ch))
                continue;

            if (char.IsControl(ch) && !char.IsWhiteSpace(ch))
                continue;

            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasWhitespace)
                {
                    builder.Append(' ');
                    previousWasWhitespace = true;
                }
                continue;
            }

            builder.Append(ch);
            previousWasWhitespace = false;
        }

        if (builder.Length > 0 && builder[^1] == ' ')
            builder.Length--;

        return builder.ToString();
    }

    /// <summary>
    /// Validates vector dimensionality and numeric health, and applies L2 unit-normalization when required
    /// (mandatory for Elasticsearch dot_product similarity).
    /// </summary>
    public static float[]? ValidateAndPrepareVector(float[]? vector, int expectedDimensions, string similarity)
    {
        if (vector is null || vector.Length != expectedDimensions)
            return null;

        double sumSquares = 0d;
        for (var i = 0; i < vector.Length; i++)
        {
            var value = vector[i];
            if (!float.IsFinite(value))
                return null;

            sumSquares += (double)value * value;
        }

        if (sumSquares <= 1e-12d)
            return null;

        if (!string.Equals(similarity, VectorSimilarityMetrics.DotProduct, StringComparison.OrdinalIgnoreCase))
            return vector;

        var norm = (float)Math.Sqrt(sumSquares);
        var normalized = new float[vector.Length];
        for (var i = 0; i < vector.Length; i++)
        {
            normalized[i] = vector[i] / norm;
        }

        return normalized;
    }

    private static string BuildCategoryPath(string? parentCategoryName, string? categoryName)
    {
        var parent = NormalizeText(parentCategoryName);
        var child = NormalizeText(categoryName);

        if (parent.Length > 0 && child.Length > 0 && !string.Equals(parent, child, StringComparison.OrdinalIgnoreCase))
            return $"{parent} > {child}";

        return child.Length > 0 ? child : parent;
    }

    private static bool IsArabicDiacritic(char ch) =>
        (ch >= '\u064B' && ch <= '\u065F') ||
        ch == '\u0670' ||
        (ch >= '\u06D6' && ch <= '\u06ED') ||
        CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark && ch >= '\u0600' && ch <= '\u06FF';

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength].TrimEnd();
}
