using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ElasticsearchProductSearchService(
    ElasticsearchClient client,
    IOptions<ElasticsearchOptions> options,
    ILogger<ElasticsearchProductSearchService> logger) : IProductSearchService
{
    private readonly ElasticsearchOptions _options = options.Value;

    private static readonly Field[] SummarySourceFields =
    [
        new("id"),
        new("name"),
        new("sku"),
        new("basePrice"),
        new("discountPrice"),
        new("isActive"),
        new("isFeatured"),
        new("averageRating"),
        new("version"),
        new("brandId"),
        new("brandName"),
        new("categoryId"),
        new("categoryName"),
        new("createdAt"),
        new("deletedAt"),
        new("mainImageUrl"),
        new("isInStock")
    ];

    private static readonly Field[] SuggestionSourceFields =
    [
        new("id"),
        new("name"),
        new("sku"),
        new("basePrice"),
        new("discountPrice"),
        new("brandName"),
        new("categoryName"),
        new("mainImageUrl")
    ];

    public bool IsEnabled => _options.Enabled;

    public async Task<PagedResult<ProductSummaryDto>?> SearchAsync(
        ProductSearch search,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            return null;

        var searchTerm = string.IsNullOrWhiteSpace(search.Search) ? null : search.Search.Trim();
        var from = checked((search.Page - 1) * search.PageSize);

        var filters = new List<Query>
        {
            new TermQuery(new Field("isActive")) { Value = true }
        };

        if (search.BrandId.HasValue)
            filters.Add(new TermQuery(new Field("brandId")) { Value = search.BrandId.Value.ToString("D") });

        if (search.CategoryId.HasValue)
            filters.Add(new TermQuery(new Field("categoryId")) { Value = search.CategoryId.Value.ToString("D") });

        if (search.IsFeatured.HasValue)
            filters.Add(new TermQuery(new Field("isFeatured")) { Value = search.IsFeatured.Value });

        var mustQueries = new List<Query>();
        if (searchTerm is not null)
        {
            var skuNormalized = searchTerm.ToLowerInvariant();
            var shouldQueries = new List<Query>
            {
                // Exact SKU match gets highest boost.
                new TermQuery(new Field("sku"))
                {
                    Value = skuNormalized,
                    Boost = 25f
                },
                // Strict multi-token SKU match (all tokens required so partial prefix like "NS-CLOTH" does not match entire catalog).
                new MatchQuery(new Field("sku.text"))
                {
                    Query = searchTerm,
                    Operator = Operator.And,
                    Boost = 15f
                },
                // Exact phrase match on name.
                new MatchPhraseQuery(new Field("name"))
                {
                    Query = searchTerm,
                    Slop = 1,
                    Boost = 12f
                },
                // Full-text + typo-tolerant search across key product fields (excluding sku.text to avoid partial SKU noise).
                new MultiMatchQuery
                {
                    Query = searchTerm,
                    Fields = Fields.FromStrings([
                        "name^5",
                        "brandName^3",
                        "categoryName^3",
                        "description^1.5",
                        "colors^2",
                        "sizes^1.5"
                    ]),
                    Type = TextQueryType.BestFields,
                    Fuzziness = new Fuzziness("AUTO"),
                    PrefixLength = 1,
                    Operator = Operator.Or,
                    MinimumShouldMatch = new MinimumShouldMatch("75%"),
                    Boost = 4f
                },
                // Partial word / prefix matching via edge_ngram subfields.
                new MultiMatchQuery
                {
                    Query = searchTerm,
                    Fields = Fields.FromStrings([
                        "name.autocomplete^3",
                        "sku.autocomplete^3",
                        "brandName.autocomplete^2",
                        "categoryName.autocomplete^2"
                    ]),
                    Type = TextQueryType.BestFields,
                    Operator = Operator.And,
                    Boost = 3f
                }
            };

            mustQueries.Add(new BoolQuery
            {
                Should = shouldQueries,
                MinimumShouldMatch = new MinimumShouldMatch(1)
            });
        }

        var sortOptions = BuildSort(search, searchTerm is not null);

        var response = await client.SearchAsync<ProductSearchDocument>(s => s
            .Index(_options.IndexAlias)
            .From(from)
            .Size(search.PageSize)
            .Source(new Elastic.Clients.Elasticsearch.Core.Search.SourceConfig(
                new Elastic.Clients.Elasticsearch.Core.Search.SourceFilter { Includes = Fields.FromFields(SummarySourceFields) }))
            .TrackTotalHits(new Elastic.Clients.Elasticsearch.Core.Search.TrackHits(true))
            .Query(new BoolQuery
            {
                Must = mustQueries.Count > 0 ? mustQueries : null,
                Filter = filters
            })
            .Sort(sortOptions),
            cancellationToken);

        if (!response.IsValidResponse)
        {
            logger.LogWarning(
                "Elasticsearch search returned invalid response (status={Status}): {Debug}",
                response.ApiCallDetails.HttpStatusCode,
                response.DebugInformation);
            return null;
        }

        var items = response.Documents.Select(doc => doc.ToSummaryDto()).ToArray();
        var total = (int)Math.Min(response.Total, int.MaxValue);
        return new PagedResult<ProductSummaryDto>(items, search.Page, search.PageSize, total);
    }

    public async Task<IReadOnlyList<ProductSuggestionDto>?> AutocompleteAsync(
        string query,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(query))
            return [];

        var trimmed = query.Trim();
        var clampedLimit = Math.Clamp(limit, 1, 20);

        var response = await client.SearchAsync<ProductSearchDocument>(s => s
            .Index(_options.IndexAlias)
            .Size(clampedLimit)
            .Source(new Elastic.Clients.Elasticsearch.Core.Search.SourceConfig(
                new Elastic.Clients.Elasticsearch.Core.Search.SourceFilter { Includes = Fields.FromFields(SuggestionSourceFields) }))
            .Query(new BoolQuery
            {
                Filter = [new TermQuery(new Field("isActive")) { Value = true }],
                Should =
                [
                    new MatchPhrasePrefixQuery(new Field("name"))
                    {
                        Query = trimmed,
                        Boost = 8f
                    },
                    new MultiMatchQuery
                    {
                        Query = trimmed,
                        Fields = Fields.FromStrings([
                            "name.autocomplete^5",
                            "sku.autocomplete^4",
                            "brandName.autocomplete^2",
                            "categoryName.autocomplete^2"
                        ]),
                        Type = TextQueryType.BestFields,
                        Operator = Operator.And,
                        Boost = 4f
                    },
                    new MultiMatchQuery
                    {
                        Query = trimmed,
                        Fields = Fields.FromStrings([
                            "name^3",
                            "brandName^2",
                            "categoryName^2",
                            "sku.text^2"
                        ]),
                        Type = TextQueryType.BestFields,
                        Fuzziness = new Fuzziness("AUTO"),
                        PrefixLength = 1,
                        Operator = Operator.Or,
                        Boost = 2f
                    }
                ],
                MinimumShouldMatch = new MinimumShouldMatch(1)
            })
            .Sort(new List<SortOptions>
            {
                SortOptions.Score(new ScoreSort { Order = SortOrder.Desc }),
                SortOptions.Field(new Field("isFeatured"), new FieldSort { Order = SortOrder.Desc }),
                SortOptions.Field(new Field("id"), new FieldSort { Order = SortOrder.Asc })
            }),
            cancellationToken);

        if (!response.IsValidResponse)
        {
            logger.LogWarning(
                "Elasticsearch autocomplete returned invalid response (status={Status}): {Debug}",
                response.ApiCallDetails.HttpStatusCode,
                response.DebugInformation);
            return null;
        }

        return response.Documents.Select(doc => doc.ToSuggestionDto()).ToArray();
    }

    private static ICollection<SortOptions> BuildSort(ProductSearch search, bool hasSearchTerm)
    {
        var order = search.Descending ? SortOrder.Desc : SortOrder.Asc;

        // When a search term is provided and caller leaves default CreatedAt DESC, rank by relevance score.
        if (hasSearchTerm && search.Sort == ProductSort.CreatedAt && search.Descending)
        {
            return
            [
                SortOptions.Score(new ScoreSort { Order = SortOrder.Desc }),
                SortOptions.Field(new Field("isFeatured"), new FieldSort { Order = SortOrder.Desc }),
                SortOptions.Field(new Field("id"), new FieldSort { Order = SortOrder.Asc })
            ];
        }

        var primaryField = search.Sort switch
        {
            ProductSort.Name => "name.keyword",
            ProductSort.SKU => "sku",
            ProductSort.BasePrice => "basePrice",
            ProductSort.AverageRating => "averageRating",
            ProductSort.CreatedAt => "createdAt",
            _ => "createdAt"
        };

        var sorts = new List<SortOptions>
        {
            SortOptions.Field(new Field(primaryField), new FieldSort { Order = order })
        };

        if (hasSearchTerm)
            sorts.Add(SortOptions.Score(new ScoreSort { Order = SortOrder.Desc }));

        sorts.Add(SortOptions.Field(new Field("id"), new FieldSort { Order = SortOrder.Asc }));
        return sorts;
    }
}
