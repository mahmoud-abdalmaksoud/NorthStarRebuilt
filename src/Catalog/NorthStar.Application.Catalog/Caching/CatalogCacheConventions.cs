using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Application.Catalog.Caching;

/// <summary>
/// Centralized, module-owned cache policies, keys, tags, and cardinality guards for the Catalog module.
/// Keys omit the application-level Redis instance prefix (configured via Redis InstanceName, e.g. "northstar:")
/// to avoid duplicating the namespace.
/// </summary>
public static class CatalogCacheConventions
{
    public const string ModuleName = "Catalog";

    /// <summary>
    /// Guards against unbounded pagination cache key cardinality on public product listings.
    /// Pages beyond this threshold bypass the cache and query SQL Server directly.
    /// </summary>
    public const int MaxCachedListingPage = 20;

    /// <summary>
    /// Guards against unbounded pagination cache key cardinality on public product review listings.
    /// </summary>
    public const int MaxCachedReviewsPage = 10;

    public static class Policies
    {
        public const string ProductDetails = "Catalog.ProductDetails";
        public const string ProductListing = "Catalog.ProductListing";
        public const string ProductReviews = "Catalog.ProductReviews";
        public const string Categories = "Catalog.Categories";
        public const string Brands = "Catalog.Brands";
        public const string QueryEmbedding = "Catalog.QueryEmbedding";
    }

    public static class Keys
    {
        public const string Categories = "catalog:categories:v1";
        public const string Brands = "catalog:brands:v1";

        public static string ProductDetails(Guid productId) =>
            $"catalog:product:v1:{productId:D}";

        public static string ProductReviews(Guid productId, int page, int pageSize) =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"catalog:product-reviews:v1:{productId:D}:p{page}:s{pageSize}");

        public static string QueryEmbedding(string modelVersionKey, string normalizedQuery)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(modelVersionKey);
            ArgumentException.ThrowIfNullOrWhiteSpace(normalizedQuery);

            var modelHash = ComputeShortSha256(modelVersionKey.Trim().ToLowerInvariant());
            var queryHash = NormalizeSearchToken(normalizedQuery);
            return $"catalog:search-emb:v1:{modelHash}:{queryHash}";
        }

        public static string ProductListing(ProductSearch search)
        {
            ArgumentNullException.ThrowIfNull(search);

            var sort = search.Sort.ToString().ToLowerInvariant();
            var desc = search.Descending ? "1" : "0";
            var brand = search.BrandId.HasValue ? search.BrandId.Value.ToString("D") : "none";
            var category = search.CategoryId.HasValue ? search.CategoryId.Value.ToString("D") : "none";
            var featured = search.IsFeatured.HasValue ? (search.IsFeatured.Value ? "1" : "0") : "any";
            var searchToken = NormalizeSearchToken(search.Search);

            var baseKey = string.Create(
                CultureInfo.InvariantCulture,
                $"catalog:products:v1:p{search.Page}:s{search.PageSize}:sort-{sort}:d{desc}:b-{brand}:c-{category}:f-{featured}:q-{searchToken}");

            if (!search.MinPrice.HasValue && !search.MaxPrice.HasValue && !search.InStockOnly.HasValue && string.IsNullOrWhiteSpace(search.Color))
            {
                return baseKey;
            }

            var minPrice = search.MinPrice.HasValue ? search.MinPrice.Value.ToString("0.##", CultureInfo.InvariantCulture) : "none";
            var maxPrice = search.MaxPrice.HasValue ? search.MaxPrice.Value.ToString("0.##", CultureInfo.InvariantCulture) : "none";
            var inStock = search.InStockOnly.HasValue ? (search.InStockOnly.Value ? "1" : "0") : "any";
            var colorToken = NormalizeSearchToken(search.Color);

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{baseKey}:min-{minPrice}:max-{maxPrice}:stk-{inStock}:clr-{colorToken}");
        }

        /// <summary>
        /// Helper for creating explicitly scoped keys when future tenant/user-specific read models are cached.
        /// Guarantees that scoped keys cannot collide with public keys or across different scopes.
        /// </summary>
        public static string Scoped(string scopeKind, string scopeId, string resourceKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(scopeKind);
            ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
            ArgumentException.ThrowIfNullOrWhiteSpace(resourceKey);

            var normalizedKind = scopeKind.Trim().ToLowerInvariant();
            var scopeHash = ComputeShortSha256(scopeId.Trim());
            return $"scope:{normalizedKind}:{scopeHash}:{resourceKey}";
        }

        internal static string NormalizeSearchToken(string? rawSearch)
        {
            if (string.IsNullOrWhiteSpace(rawSearch))
            {
                return "none";
            }

            // Collapse whitespace and lowercase so equivalent search queries map to the same deterministic key,
            // and hash the normalized text to keep key length strictly bounded and free of delimiter characters.
            var builder = new StringBuilder(rawSearch.Length);
            var previousWasWhitespace = false;
            foreach (var ch in rawSearch.Trim())
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!previousWasWhitespace)
                    {
                        builder.Append(' ');
                        previousWasWhitespace = true;
                    }
                }
                else
                {
                    builder.Append(char.ToLowerInvariant(ch));
                    previousWasWhitespace = false;
                }
            }

            return ComputeShortSha256(builder.ToString());
        }

        private static string ComputeShortSha256(string value)
        {
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(Encoding.UTF8.GetBytes(value), hash);
            return Convert.ToHexStringLower(hash[..8]);
        }
    }

    public static class Tags
    {
        public const string Products = "catalog:products";
        public const string ProductDetails = "catalog:product-details";
        public const string Categories = "catalog:categories";
        public const string Brands = "catalog:brands";

        public static string Product(Guid productId) => $"catalog:product:{productId:D}";
        public static string ProductReviews(Guid productId) => $"catalog:product-reviews:{productId:D}";
        public static string Category(Guid categoryId) => $"catalog:category:{categoryId:D}";
        public static string Brand(Guid brandId) => $"catalog:brand:{brandId:D}";

        public static IReadOnlyCollection<string> ForProductDetails(Guid productId) =>
            [Product(productId), ProductDetails];

        public static IReadOnlyCollection<string> ForProductReviews(Guid productId) =>
            [Product(productId), ProductReviews(productId)];

        public static IReadOnlyCollection<string> ForProductListing(ProductSearch search)
        {
            ArgumentNullException.ThrowIfNull(search);

            if (!search.CategoryId.HasValue && !search.BrandId.HasValue)
            {
                return [Products];
            }

            var tags = new List<string>(3) { Products };
            if (search.CategoryId.HasValue)
            {
                tags.Add(Category(search.CategoryId.Value));
            }

            if (search.BrandId.HasValue)
            {
                tags.Add(Brand(search.BrandId.Value));
            }

            return tags;
        }
    }
}
