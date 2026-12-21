using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.MSearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ElasticsearchProductSearchService(
    ElasticsearchClient client,
    IOptions<ElasticsearchOptions> options,
    IOptions<SemanticSearchOptions> semanticOptions,
    CachedQueryEmbeddingService queryEmbeddingService,
    ILogger<ElasticsearchProductSearchService> logger) : IProductSearchService
{
    private readonly ElasticsearchOptions _options = options.Value;
    private readonly SemanticSearchOptions _semanticOptions = semanticOptions.Value;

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
        new("isInStock"),
        new("colors")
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

        var analyzed = SearchQueryAnalyzer.Analyze(search, _semanticOptions.EnableQueryConstraintExtraction);
        var from = checked((search.Page - 1) * search.PageSize);
        var filters = BuildStructuredFilters(search, analyzed, includeExtractedColorConstraint: true);

        // Plain browse without a search term or SKU-like queries skip embedding overhead entirely.
        if (!analyzed.HasSearchTerm || analyzed.IsLikelySku || !queryEmbeddingService.IsEnabled)
        {
            var lexical = await ExecuteLexicalSearchAsync(search, analyzed, filters, from, cancellationToken);
            if (lexical is { TotalCount: 0 } && !string.IsNullOrWhiteSpace(analyzed.ExtractedColorHint))
            {
                var relaxedFilters = BuildStructuredFilters(search, analyzed, includeExtractedColorConstraint: false);
                return await ExecuteLexicalSearchAsync(search, analyzed, relaxedFilters, from, cancellationToken);
            }
            return lexical;
        }

        // Generate (or read cached) query vector; gracefully fall back to lexical-only if unavailable/timed out.
        var queryVector = await queryEmbeddingService.GetQueryEmbeddingAsync(analyzed.SemanticQuery!, cancellationToken);
        if (queryVector is null)
        {
            logger.LogDebug(
                "Query embedding unavailable for query (lang={Language}); degrading gracefully to lexical search.",
                analyzed.Language);
            return await ExecuteLexicalSearchAsync(search, analyzed, filters, from, cancellationToken);
        }

        var isRelevanceSort = search.Sort == ProductSort.CreatedAt && search.Descending;
        var fusionWindow = Math.Clamp(_semanticOptions.FusionWindowSize, 20, 500);

        PagedResult<ProductSummaryDto>? hybridResult;
        if (isRelevanceSort && from + search.PageSize <= fusionWindow)
        {
            hybridResult = await ExecuteHybridRrfSearchAsync(search, analyzed, filters, queryVector, from, fusionWindow, cancellationToken);
        }
        else
        {
            // Explicit non-relevance sorts (price/rating/name/date) or deep pagination execute a single combined
            // bool query (lexical OR semantic kNN) so Elasticsearch handles global sorting and pagination accurately.
            hybridResult = await ExecuteHybridSortedSearchAsync(search, analyzed, filters, queryVector, from, cancellationToken);
        }

        // Zero-result safeguard ONLY for inferred natural-language color hints (never relaxes explicit API filters).
        if (hybridResult is { TotalCount: 0 } && !string.IsNullOrWhiteSpace(analyzed.ExtractedColorHint))
        {
            var relaxedFilters = BuildStructuredFilters(search, analyzed, includeExtractedColorConstraint: false);
            return isRelevanceSort && from + search.PageSize <= fusionWindow
                ? await ExecuteHybridRrfSearchAsync(search, analyzed, relaxedFilters, queryVector, from, fusionWindow, cancellationToken)
                : await ExecuteHybridSortedSearchAsync(search, analyzed, relaxedFilters, queryVector, from, cancellationToken);
        }

        return hybridResult;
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
            .Source(new SourceConfig(
                new SourceFilter { Includes = Fields.FromFields(SuggestionSourceFields) }))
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

    private async Task<PagedResult<ProductSummaryDto>?> ExecuteHybridRrfSearchAsync(
        ProductSearch search,
        AnalyzedSearchQuery analyzed,
        List<Query> filters,
        float[] queryVector,
        int from,
        int fusionWindow,
        CancellationToken cancellationToken)
    {
        var lexicalBool = BuildLexicalBoolQuery(analyzed, filters);
        var knnQuery = BuildSemanticKnnQuery(queryVector, filters, fusionWindow);
        var sourceConfig = new SourceConfig(new SourceFilter { Includes = Fields.FromFields(SummarySourceFields) });

        var lexicalItem = new SearchRequestItem(
            new MultisearchHeader { Indices = _options.IndexAlias },
            new MultisearchBody
            {
                From = 0,
                Size = fusionWindow,
                Source = sourceConfig,
                TrackTotalHits = new TrackHits(true),
                Query = lexicalBool,
                Sort = BuildSort(search, hasSearchTerm: true)
            });

        var semanticItem = new SearchRequestItem(
            new MultisearchHeader { Indices = _options.IndexAlias },
            new MultisearchBody
            {
                From = 0,
                Size = fusionWindow,
                Source = sourceConfig,
                TrackTotalHits = new TrackHits(true),
                Query = knnQuery
            });

        var msearchResponse = await client.MultiSearchAsync<ProductSearchDocument>(m => m
            .AddSearches(lexicalItem)
            .AddSearches(semanticItem),
            cancellationToken);

        if (!msearchResponse.IsValidResponse || msearchResponse.Responses.Count == 0)
        {
            logger.LogWarning(
                "Elasticsearch hybrid _msearch returned invalid response (status={Status}); degrading to lexical search. {Debug}",
                msearchResponse.ApiCallDetails.HttpStatusCode,
                msearchResponse.DebugInformation);
            return await ExecuteLexicalSearchAsync(search, analyzed, filters, from, cancellationToken);
        }

        MultiSearchItem<ProductSearchDocument>? lexicalSuccess = null;
        MultiSearchItem<ProductSearchDocument>? semanticSuccess = null;

        var responses = msearchResponse.Responses.ToArray();
        responses[0].Match(
            success => lexicalSuccess = success,
            error => logger.LogWarning("Lexical sub-search in hybrid _msearch failed: {Reason}", error.Error?.Reason));

        if (responses.Length > 1)
        {
            responses[1].Match(
                success => semanticSuccess = success,
                error => logger.LogWarning(
                    "Semantic kNN sub-search failed (index may not yet have dense_vector mapping); using lexical results only: {Reason}",
                    error.Error?.Reason));
        }

        if (lexicalSuccess is null && semanticSuccess is null)
            return null;

        var normalizedQuerySku = analyzed.OriginalQuery?.Trim().ToLowerInvariant();
        var colorHint = analyzed.ExtractedColorHint;

        var lexicalCandidates = MapHits(lexicalSuccess, normalizedQuerySku, colorHint);
        var semanticCandidates = MapHits(semanticSuccess, normalizedQuerySku: null, colorHint);

        var fused = HybridRankFusion.Fuse(
            lexicalCandidates,
            semanticCandidates,
            _semanticOptions.RrfK,
            _semanticOptions.LexicalWeight,
            _semanticOptions.SemanticWeight,
            pinExactSkuMatches: true);

        var pageItems = fused
            .Skip(from)
            .Take(search.PageSize)
            .Select(c => c.Document.ToSummaryDto())
            .ToArray();

        var lexicalTotal = (int)Math.Min(lexicalSuccess?.Total ?? 0, int.MaxValue);
        var total = Math.Max(fused.Count, lexicalTotal);

        logger.LogDebug(
            "Hybrid RRF search completed (lang={Language}, lexicalHits={LexicalCount}, semanticHits={SemanticCount}, fused={FusedCount}, returned={Returned}).",
            analyzed.Language,
            lexicalCandidates.Count,
            semanticCandidates.Count,
            fused.Count,
            pageItems.Length);

        return new PagedResult<ProductSummaryDto>(pageItems, search.Page, search.PageSize, total);
    }

    private async Task<PagedResult<ProductSummaryDto>?> ExecuteHybridSortedSearchAsync(
        ProductSearch search,
        AnalyzedSearchQuery analyzed,
        List<Query> filters,
        float[] queryVector,
        int from,
        CancellationToken cancellationToken)
    {
        var lexicalMust = BuildLexicalMatchQuery(analyzed);
        var knnQuery = BuildSemanticKnnQuery(queryVector, filters, Math.Max(_semanticOptions.KnnTopK, from + search.PageSize));

        var combinedQuery = new BoolQuery
        {
            Filter = filters,
            Should = [lexicalMust, knnQuery],
            MinimumShouldMatch = new MinimumShouldMatch(1)
        };

        var response = await client.SearchAsync<ProductSearchDocument>(s => s
            .Index(_options.IndexAlias)
            .From(from)
            .Size(search.PageSize)
            .Source(new SourceConfig(new SourceFilter { Includes = Fields.FromFields(SummarySourceFields) }))
            .TrackTotalHits(new TrackHits(true))
            .Query(combinedQuery)
            .Sort(BuildSort(search, hasSearchTerm: true)),
            cancellationToken);

        if (!response.IsValidResponse)
        {
            logger.LogWarning(
                "Hybrid sorted search failed (status={Status}); degrading gracefully to lexical-only search.",
                response.ApiCallDetails.HttpStatusCode);
            return await ExecuteLexicalSearchAsync(search, analyzed, filters, from, cancellationToken);
        }

        var items = response.Documents.Select(doc => doc.ToSummaryDto()).ToArray();
        var total = (int)Math.Min(response.Total, int.MaxValue);
        return new PagedResult<ProductSummaryDto>(items, search.Page, search.PageSize, total);
    }

    private async Task<PagedResult<ProductSummaryDto>?> ExecuteLexicalSearchAsync(
        ProductSearch search,
        AnalyzedSearchQuery analyzed,
        List<Query> filters,
        int from,
        CancellationToken cancellationToken)
    {
        var query = BuildLexicalBoolQuery(analyzed, filters);
        var sortOptions = BuildSort(search, analyzed.HasSearchTerm);

        var response = await client.SearchAsync<ProductSearchDocument>(s => s
            .Index(_options.IndexAlias)
            .From(from)
            .Size(search.PageSize)
            .Source(new SourceConfig(
                new SourceFilter { Includes = Fields.FromFields(SummarySourceFields) }))
            .TrackTotalHits(new TrackHits(true))
            .Query(query)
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

    private List<Query> BuildStructuredFilters(ProductSearch search, AnalyzedSearchQuery analyzed, bool includeExtractedColorConstraint)
    {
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

        if (analyzed.EffectiveMinPrice.HasValue || analyzed.EffectiveMaxPrice.HasValue)
        {
            var range = new NumberRangeQuery(new Field("effectivePrice"));
            if (analyzed.EffectiveMinPrice.HasValue)
                range.Gte = (double)analyzed.EffectiveMinPrice.Value;
            if (analyzed.EffectiveMaxPrice.HasValue)
                range.Lte = (double)analyzed.EffectiveMaxPrice.Value;
            filters.Add(range);
        }

        if (analyzed.EffectiveInStockOnly)
            filters.Add(new TermQuery(new Field("isInStock")) { Value = true });

        if (!string.IsNullOrWhiteSpace(analyzed.ExplicitColorFilter))
        {
            filters.Add(new TermQuery(new Field("colors")) { Value = analyzed.ExplicitColorFilter });
        }
        else if (includeExtractedColorConstraint && !string.IsNullOrWhiteSpace(analyzed.ExtractedColorHint))
        {
            // Enforce color alignment on natural-language color queries (e.g. "black jacket" / "فستان أسود")
            // so semantically similar products of contrasting colors do not override explicit color intent.
            filters.Add(new BoolQuery
            {
                Should =
                [
                    new TermQuery(new Field("colors")) { Value = analyzed.ExtractedColorHint },
                    new MatchQuery(new Field("name")) { Query = analyzed.ExtractedColorHint }
                ],
                MinimumShouldMatch = new MinimumShouldMatch(1)
            });
        }

        return filters;
    }

    private static BoolQuery BuildLexicalBoolQuery(AnalyzedSearchQuery analyzed, List<Query> filters)
    {
        var mustQueries = new List<Query>();
        var shouldBoosts = new List<Query>();

        if (analyzed.HasSearchTerm)
        {
            mustQueries.Add(BuildLexicalMatchQuery(analyzed));
        }

        if (!string.IsNullOrWhiteSpace(analyzed.ExtractedColorHint))
        {
            shouldBoosts.Add(new TermQuery(new Field("colors"))
            {
                Value = analyzed.ExtractedColorHint,
                Boost = 4f
            });
        }

        return new BoolQuery
        {
            Must = mustQueries.Count > 0 ? mustQueries : null,
            Should = shouldBoosts.Count > 0 ? shouldBoosts : null,
            Filter = filters
        };
    }

    private static BoolQuery BuildLexicalMatchQuery(AnalyzedSearchQuery analyzed)
    {
        var searchTerm = analyzed.LexicalQuery!;
        var skuNormalized = (analyzed.OriginalQuery ?? searchTerm).Trim().ToLowerInvariant();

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
            // Full-text + typo-tolerant search across key product fields (including parent category context).
            new MultiMatchQuery
            {
                Query = searchTerm,
                Fields = Fields.FromStrings([
                    "name^5",
                    "brandName^3",
                    "categoryName^3",
                    "parentCategoryName^2",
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

        return new BoolQuery
        {
            Should = shouldQueries,
            MinimumShouldMatch = new MinimumShouldMatch(1)
        };
    }

    private KnnQuery BuildSemanticKnnQuery(float[] queryVector, List<Query> filters, int requestedK)
    {
        var k = Math.Clamp(Math.Max(_semanticOptions.KnnTopK, requestedK), 5, 500);
        var numCandidates = Math.Clamp(Math.Max(_semanticOptions.KnnCandidates, k * 2), k, 1000);

        // Enforce mandatory structured filters + embedding model version isolation inside kNN pre-filtering.
        var knnFilters = new List<Query>(filters.Count + 1);
        knnFilters.AddRange(filters);
        knnFilters.Add(new TermQuery(new Field("embeddingModel")) { Value = queryEmbeddingService.ModelVersionKey });

        var knn = new KnnQuery
        {
            Field = new Field("embedding"),
            QueryVector = queryVector,
            k = k,
            NumCandidates = numCandidates,
            Filter = knnFilters
        };

        if (_semanticOptions.MinSimilarity > 0f)
        {
            knn.Similarity = _semanticOptions.MinSimilarity;
        }

        return knn;
    }

    private static IReadOnlyList<RankedSearchCandidate<ProductSearchDocument>> MapHits(
        MultiSearchItem<ProductSearchDocument>? response,
        string? normalizedQuerySku,
        string? colorHint)
    {
        if (response is null || response.Hits.Count == 0)
            return [];

        var list = new List<RankedSearchCandidate<ProductSearchDocument>>(response.Hits.Count);
        foreach (var hit in response.Hits)
        {
            if (hit.Source is null)
                continue;

            var doc = hit.Source;
            var isExactSku = !string.IsNullOrEmpty(normalizedQuerySku)
                && string.Equals(doc.SKU, normalizedQuerySku, StringComparison.OrdinalIgnoreCase);

            var matchesColor = !string.IsNullOrEmpty(colorHint)
                && (doc.Colors.Any(c => string.Equals(c, colorHint, StringComparison.OrdinalIgnoreCase))
                    || doc.Name.Contains(colorHint, StringComparison.OrdinalIgnoreCase));

            list.Add(new RankedSearchCandidate<ProductSearchDocument>(
                doc.Id,
                doc,
                hit.Score ?? 0d,
                doc.IsFeatured,
                isExactSku,
                matchesColor));
        }

        return list;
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
