using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Infrastructure.Catalog.Search;

internal enum QueryLanguage
{
    Unknown = 0,
    English = 1,
    Arabic = 2,
    Mixed = 3
}

internal sealed record AnalyzedSearchQuery(
    string? OriginalQuery,
    string? LexicalQuery,
    string? SemanticQuery,
    QueryLanguage Language,
    bool IsLikelySku,
    decimal? EffectiveMinPrice,
    decimal? EffectiveMaxPrice,
    bool EffectiveInStockOnly,
    string? ExplicitColorFilter,
    string? ExtractedColorHint)
{
    public bool HasSearchTerm => !string.IsNullOrWhiteSpace(LexicalQuery);
}

/// <summary>
/// Lightweight, deterministic rule-based query processor (< 0.5 ms, zero LLM dependency).
/// Supports English, Arabic, and mixed queries; detects SKU fast-path; extracts explicit numeric price,
/// availability, and color intent without ever overriding explicit API query parameters.
/// </summary>
internal static partial class SearchQueryAnalyzer
{
    private static readonly Dictionary<string, string> ColorLexicon = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "black",
        ["أسود"] = "black",
        ["اسود"] = "black",
        ["سوداء"] = "black",
        ["سودا"] = "black",
        ["white"] = "white",
        ["أبيض"] = "white",
        ["ابيض"] = "white",
        ["بيضاء"] = "white",
        ["navy"] = "navy",
        ["كحلي"] = "navy",
        ["كحلى"] = "navy",
        ["blue"] = "blue",
        ["أزرق"] = "blue",
        ["ازرق"] = "blue",
        ["زرقاء"] = "blue",
        ["red"] = "red",
        ["أحمر"] = "red",
        ["احمر"] = "red",
        ["حمراء"] = "red",
        ["green"] = "green",
        ["أخضر"] = "green",
        ["اخضر"] = "green",
        ["خضراء"] = "green",
        ["olive"] = "olive",
        ["زيتوني"] = "olive",
        ["زيتونى"] = "olive",
        ["burgundy"] = "burgundy",
        ["نبيتي"] = "burgundy",
        ["نبيتى"] = "burgundy",
        ["عنابي"] = "burgundy",
        ["cream"] = "cream",
        ["كريمي"] = "cream",
        ["كريمى"] = "cream",
        ["beige"] = "beige",
        ["بيج"] = "beige",
        ["brown"] = "brown",
        ["بني"] = "brown",
        ["بنى"] = "brown",
        ["gray"] = "gray",
        ["grey"] = "gray",
        ["رمادي"] = "gray",
        ["رمادى"] = "gray",
        ["رصاصي"] = "gray",
        ["stone"] = "stone",
        ["pink"] = "pink",
        ["وردي"] = "pink",
        ["وردى"] = "pink",
        ["زهري"] = "pink",
        ["yellow"] = "yellow",
        ["أصفر"] = "yellow",
        ["اصفر"] = "yellow"
    };

    public static AnalyzedSearchQuery Analyze(ProductSearch search, bool enableConstraintExtraction)
    {
        ArgumentNullException.ThrowIfNull(search);

        var explicitColor = string.IsNullOrWhiteSpace(search.Color) ? null : search.Color.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(search.Search))
        {
            return new AnalyzedSearchQuery(
                OriginalQuery: null,
                LexicalQuery: null,
                SemanticQuery: null,
                Language: QueryLanguage.Unknown,
                IsLikelySku: false,
                EffectiveMinPrice: search.MinPrice,
                EffectiveMaxPrice: search.MaxPrice,
                EffectiveInStockOnly: search.InStockOnly == true,
                ExplicitColorFilter: explicitColor,
                ExtractedColorHint: null);
        }

        var original = search.Search.Trim();
        var normalized = NormalizeDigitsAndScript(ProductEmbeddingTextBuilder.NormalizeText(original));
        var language = DetectLanguage(normalized);
        var isLikelySku = SkuPattern().IsMatch(normalized);

        if (!enableConstraintExtraction || isLikelySku)
        {
            return new AnalyzedSearchQuery(
                OriginalQuery: original,
                LexicalQuery: normalized,
                SemanticQuery: normalized,
                Language: language,
                IsLikelySku: isLikelySku,
                EffectiveMinPrice: search.MinPrice,
                EffectiveMaxPrice: search.MaxPrice,
                EffectiveInStockOnly: search.InStockOnly == true,
                ExplicitColorFilter: explicitColor,
                ExtractedColorHint: null);
        }

        var working = normalized;
        decimal? extractedMin = null;
        decimal? extractedMax = null;
        var extractedInStock = false;

        // 1. Price range: "between 200 and 500" / "from 200 to 500" / "بين 200 و 500"
        var rangeMatch = EnglishRangePriceRegex().Match(working);
        if (!rangeMatch.Success)
            rangeMatch = ArabicRangePriceRegex().Match(working);

        if (rangeMatch.Success
            && TryParseDecimal(rangeMatch.Groups["low"].Value, out var low)
            && TryParseDecimal(rangeMatch.Groups["high"].Value, out var high)
            && low <= high)
        {
            extractedMin = low;
            extractedMax = high;
            working = RemoveSpan(working, rangeMatch.Index, rangeMatch.Length);
        }
        else
        {
            // 2. Price ceiling: "under $100", "below 500 egp", "less than 1000", "اقل من 500", "تحت 1000"
            var maxMatch = EnglishMaxPriceRegex().Match(working);
            if (!maxMatch.Success)
                maxMatch = ArabicMaxPriceRegex().Match(working);

            if (maxMatch.Success && TryParseDecimal(maxMatch.Groups["val"].Value, out var maxVal))
            {
                extractedMax = maxVal;
                working = RemoveSpan(working, maxMatch.Index, maxMatch.Length);
            }

            // 3. Price floor: "over $50", "above 300", "more than 200", "اكثر من 300", "فوق 500"
            var minMatch = EnglishMinPriceRegex().Match(working);
            if (!minMatch.Success)
                minMatch = ArabicMinPriceRegex().Match(working);

            if (minMatch.Success && TryParseDecimal(minMatch.Groups["val"].Value, out var minVal))
            {
                extractedMin = minVal;
                working = RemoveSpan(working, minMatch.Index, minMatch.Length);
            }
        }

        // 4. Availability intent: "in stock", "available", "متوفر", "متاح"
        var stockMatch = AvailabilityRegex().Match(working);
        if (stockMatch.Success)
        {
            extractedInStock = true;
            working = RemoveSpan(working, stockMatch.Index, stockMatch.Length);
        }

        // 5. Color hint extraction (soft boost, never overrides explicit API search.Color)
        string? extractedColorHint = null;
        if (explicitColor is null)
        {
            foreach (var token in TokenizeForLookup(working))
            {
                if (ColorLexicon.TryGetValue(token, out var canonicalColor))
                {
                    extractedColorHint = canonicalColor;
                    break;
                }
            }
        }

        var cleanedSemantic = CollapseWhitespace(working);
        if (string.IsNullOrWhiteSpace(cleanedSemantic))
            cleanedSemantic = normalized;

        // Explicit API parameters always win over natural-language extracted constraints.
        var effectiveMin = search.MinPrice ?? extractedMin;
        var effectiveMax = search.MaxPrice ?? extractedMax;
        if (effectiveMin.HasValue && effectiveMax.HasValue && effectiveMin.Value > effectiveMax.Value)
        {
            // Guard against contradictory extracted constraint combined with explicit API bound.
            effectiveMin = search.MinPrice;
            effectiveMax = search.MaxPrice;
        }

        var effectiveInStock = search.InStockOnly ?? extractedInStock;

        return new AnalyzedSearchQuery(
            OriginalQuery: original,
            LexicalQuery: cleanedSemantic,
            SemanticQuery: cleanedSemantic,
            Language: language,
            IsLikelySku: false,
            EffectiveMinPrice: effectiveMin,
            EffectiveMaxPrice: effectiveMax,
            EffectiveInStockOnly: effectiveInStock,
            ExplicitColorFilter: explicitColor,
            ExtractedColorHint: extractedColorHint);
    }

    internal static QueryLanguage DetectLanguage(string text)
    {
        var hasArabic = false;
        var hasLatin = false;

        foreach (var ch in text)
        {
            if ((ch >= '\u0600' && ch <= '\u06FF') || (ch >= '\u0750' && ch <= '\u077F') || (ch >= '\u08A0' && ch <= '\u08FF'))
                hasArabic = true;
            else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))
                hasLatin = true;

            if (hasArabic && hasLatin)
                return QueryLanguage.Mixed;
        }

        if (hasArabic) return QueryLanguage.Arabic;
        if (hasLatin) return QueryLanguage.English;
        return QueryLanguage.Unknown;
    }

    private static string NormalizeDigitsAndScript(string input)
    {
        var builder = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            // Convert Arabic-Indic (٠-٩) and Extended Arabic-Indic (۰-۹) digits to ASCII 0-9.
            if (ch >= '\u0660' && ch <= '\u0669')
                builder.Append((char)('0' + (ch - '\u0660')));
            else if (ch >= '\u06F0' && ch <= '\u06F9')
                builder.Append((char)('0' + (ch - '\u06F0')));
            else
                builder.Append(ch);
        }
        return builder.ToString();
    }

    private static IEnumerable<string> TokenizeForLookup(string text)
    {
        foreach (Match match in WordTokenRegex().Matches(text))
        {
            yield return match.Value;
        }
    }

    private static bool TryParseDecimal(string raw, out decimal value)
    {
        var cleaned = raw.Replace(",", string.Empty, StringComparison.Ordinal);
        return decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0m;
    }

    private static string RemoveSpan(string text, int index, int length) =>
        string.Concat(text.AsSpan(0, index), " ", text.AsSpan(index + length));

    private static string CollapseWhitespace(string text) =>
        MultiSpaceRegex().Replace(text.Trim(), " ");

    // Matches structured SKU codes such as "NS-CLOTH-001", "SKU-1234", "AB123456" (single token with digits)
    [GeneratedRegex(@"^(?:[A-Za-z]{2,8}[-_][A-Za-z0-9]{2,}(?:[-_][A-Za-z0-9]+)*|[A-Za-z]{2,4}\d{3,}[A-Za-z0-9-]*)$", RegexOptions.Compiled)]
    private static partial Regex SkuPattern();

    [GeneratedRegex(@"\b(?:between|from)\s*[\$€£]?\s*(?<low>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:and|to|-)\s*[\$€£]?\s*(?<high>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:usd|egp|eur|gbp|dollars?|pounds?|جنيه|دولار)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EnglishRangePriceRegex();

    [GeneratedRegex(@"(?:بين|من)\s*(?<low>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:و|الى|إلى|-)\s*(?<high>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:جنيه|دولار|egp|usd)?", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ArabicRangePriceRegex();

    [GeneratedRegex(@"\b(?:under|below|less\s+than|up\s+to|max|maximum|cheaper\s+than)\s*[\$€£]?\s*(?<val>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:usd|egp|eur|gbp|dollars?|pounds?)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EnglishMaxPriceRegex();

    [GeneratedRegex(@"(?:اقل\s+من|أقل\s+من|تحت|بحد\s+اقصى|بحد\s+أقصى|ارخص\s+من|أرخص\s+من)\s*(?<val>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:جنيه|دولار|egp|usd)?", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ArabicMaxPriceRegex();

    [GeneratedRegex(@"\b(?:over|above|more\s+than|at\s+least|min|minimum)\s*[\$€£]?\s*(?<val>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:usd|egp|eur|gbp|dollars?|pounds?)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EnglishMinPriceRegex();

    [GeneratedRegex(@"(?:اكثر\s+من|أكثر\s+من|فوق|على\s+الاقل|على\s+الأقل)\s*(?<val>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?:جنيه|دولار|egp|usd)?", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ArabicMinPriceRegex();

    [GeneratedRegex(@"(?:\b(?:in\s+stock|available(?:\s+now)?)\b|(?:متوفر[ةه]?|متاح[ةه]?))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AvailabilityRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.Compiled)]
    private static partial Regex WordTokenRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();
}
