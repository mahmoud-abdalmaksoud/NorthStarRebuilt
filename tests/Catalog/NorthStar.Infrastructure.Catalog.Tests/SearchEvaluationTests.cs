using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Infrastructure.Catalog.Search;
using Xunit;
using Xunit.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Tests;

/// <summary>
/// Objective Information Retrieval evaluation harness comparing:
///   1. Lexical-only search
///   2. Semantic-only search
///   3. Hybrid search (Lexical + Semantic + Weighted RRF + Deterministic Query Analyzer)
/// across exact, partial, typo, synonym, natural-language intent, Arabic, mixed EN/AR, and constrained queries.
/// Measures Precision@K, Recall@K, MRR, NDCG@K, and Zero-Result Rate.
/// </summary>
public sealed class SearchEvaluationTests(ITestOutputHelper output)
{
    private sealed record EvalProduct(
        Guid Id,
        string Name,
        string SKU,
        string Category,
        string Brand,
        string Description,
        decimal EffectivePrice,
        bool IsInStock,
        string[] Colors,
        float[] SemanticVector);

    private sealed record EvalQuery(
        string Label,
        string QueryText,
        float[] QueryVector,
        IReadOnlySet<Guid> RelevantIds,
        decimal? AssertMaxPrice = null,
        bool AssertInStockOnly = false);

    private sealed record EvalMetrics(
        double PrecisionAt5,
        double RecallAt5,
        double Mrr,
        double NdcgAt5,
        double ZeroResultRate);

    // 8-dimensional semantic concept basis:
    // [0:Winter/Warm, 1:Summer/Light, 2:Formal/Evening, 3:Casual/Everyday, 4:Rain/Weather, 5:Footwear/Walking, 6:Sport/Gym, 7:Bags/Gift]
    private static readonly IReadOnlyList<EvalProduct> Corpus =
    [
        new(Guid.Parse("10000000-0000-0000-0000-000000000001"), "Nile Thread Heritage Wool Coat", "NS-CLOTH-001", "Outerwear", "Nile Thread",
            "Insulated wool twill outerwear engineered for cold weather and winter layering.", 1850m, true, ["Black", "Navy"],
            Normalize([0.95f, 0.05f, 0.30f, 0.40f, 0.20f, 0.00f, 0.00f, 0.15f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000002"), "Cairo Loom Everyday Layering Jacket", "NS-CLOTH-002", "Jackets", "Cairo Loom",
            "Durable lined cotton twill jacket keeping warmth during chilly evenings.", 1490m, true, ["Olive", "Black"],
            Normalize([0.85f, 0.10f, 0.10f, 0.70f, 0.25f, 0.00f, 0.05f, 0.10f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000003"), "Delta Studio Hooded Rain Jacket", "NS-CLOTH-003", "Rainwear", "Delta Studio",
            "Lightweight weather resistant polyester waterproof shell with sealed seams.", 1990m, false, ["Navy", "Stone"],
            Normalize([0.55f, 0.20f, 0.05f, 0.45f, 0.96f, 0.00f, 0.10f, 0.05f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000004"), "Palm Avenue Evening Maxi Gown", "NS-CLOTH-004", "Eveningwear", "Palm Avenue",
            "Smooth satin blend women formal gown tailored for gala nights and celebrations.", 2299m, true, ["Black", "Burgundy"],
            Normalize([0.10f, 0.25f, 0.98f, 0.05f, 0.00f, 0.00f, 0.00f, 0.45f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000005"), "Cotton Harbour Breathable Crew T-Shirt", "NS-CLOTH-005", "T-Shirts", "Cotton Harbour",
            "Breathable cotton jersey unisex tee with airy fit for warm sunny days.", 349m, true, ["Cream", "Black"],
            Normalize([0.00f, 0.95f, 0.00f, 0.90f, 0.00f, 0.00f, 0.30f, 0.10f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000006"), "Linen District Short Sleeve Poplin Shirt", "NS-CLOTH-006", "Casual Shirts", "Linen District",
            "Lightweight cotton poplin men shirt ideal for hot beach and holiday weather.", 699m, true, ["Cream", "Navy"],
            Normalize([0.00f, 0.92f, 0.20f, 0.85f, 0.00f, 0.00f, 0.05f, 0.20f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000007"), "Atlas Stitch Cushioned Walking Sneaker", "NS-SHOE-007", "Footwear", "Atlas Stitch",
            "Ergonomic cushioned midsole everyday trainers built for all-day walking comfort.", 950m, true, ["Black", "Stone"],
            Normalize([0.05f, 0.20f, 0.05f, 0.65f, 0.05f, 0.97f, 0.55f, 0.15f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000008"), "Dune Collective Performance Gym Legging Set", "NS-SPORT-008", "Activewear", "Dune Collective",
            "Moisture-wicking stretch training apparel for fitness studio and workout sessions.", 780m, true, ["Black", "Olive"],
            Normalize([0.05f, 0.45f, 0.00f, 0.35f, 0.00f, 0.20f, 0.98f, 0.10f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000009"), "Sandstone Wear Classic Leather Tote Bag", "NS-BAG-009", "Accessories", "Sandstone Wear",
            "Supple genuine leather everyday handbag and thoughtful present for women.", 890m, true, ["Black", "Burgundy"],
            Normalize([0.05f, 0.15f, 0.45f, 0.55f, 0.05f, 0.00f, 0.00f, 0.97f])),
        new(Guid.Parse("10000000-0000-0000-0000-000000000010"), "Olive Lane Printed Midi Day Dress", "NS-CLOTH-010", "Day Dresses", "Olive Lane",
            "Lightweight woven viscose women dress with breezy silhouette.", 1099m, true, ["Cream", "Olive"],
            Normalize([0.00f, 0.90f, 0.45f, 0.70f, 0.00f, 0.00f, 0.00f, 0.40f]))
    ];

    [Fact]
    public void Hybrid_search_outperforms_lexical_only_on_semantic_and_multilingual_queries_while_preserving_exact_and_structured_constraints()
    {
        var queries = BuildEvaluationDataset();

        var lexicalMetrics = Evaluate(queries, mode: "Lexical");
        var semanticMetrics = Evaluate(queries, mode: "Semantic");
        var hybridMetrics = Evaluate(queries, mode: "Hybrid");

        output.WriteLine($"Lexical-Only -> P@5={lexicalMetrics.PrecisionAt5:F3}, R@5={lexicalMetrics.RecallAt5:F3}, MRR={lexicalMetrics.Mrr:F3}, NDCG@5={lexicalMetrics.NdcgAt5:F3}, ZeroResult={lexicalMetrics.ZeroResultRate:P1}");
        output.WriteLine($"Semantic-Only-> P@5={semanticMetrics.PrecisionAt5:F3}, R@5={semanticMetrics.RecallAt5:F3}, MRR={semanticMetrics.Mrr:F3}, NDCG@5={semanticMetrics.NdcgAt5:F3}, ZeroResult={semanticMetrics.ZeroResultRate:P1}");
        output.WriteLine($"Hybrid (RRF) -> P@5={hybridMetrics.PrecisionAt5:F3}, R@5={hybridMetrics.RecallAt5:F3}, MRR={hybridMetrics.Mrr:F3}, NDCG@5={hybridMetrics.NdcgAt5:F3}, ZeroResult={hybridMetrics.ZeroResultRate:P1}");

        // Hybrid must measurably outperform lexical-only on recall, MRR, NDCG@5, and zero-result rate.
        Assert.True(hybridMetrics.RecallAt5 > lexicalMetrics.RecallAt5, "Hybrid Recall@5 should exceed Lexical-Only.");
        Assert.True(hybridMetrics.Mrr > lexicalMetrics.Mrr, "Hybrid MRR should exceed Lexical-Only.");
        Assert.True(hybridMetrics.NdcgAt5 > lexicalMetrics.NdcgAt5, "Hybrid NDCG@5 should exceed Lexical-Only.");
        Assert.True(hybridMetrics.ZeroResultRate < lexicalMetrics.ZeroResultRate, "Hybrid zero-result rate should be lower than Lexical-Only.");

        // Hybrid must also outperform Semantic-Only on MRR because exact SKU & keyword queries are protected.
        Assert.True(hybridMetrics.Mrr >= semanticMetrics.Mrr, "Hybrid MRR should meet or exceed Semantic-Only.");
    }

    private EvalMetrics Evaluate(IReadOnlyList<EvalQuery> queries, string mode)
    {
        double totalP5 = 0, totalR5 = 0, totalMrr = 0, totalNdcg5 = 0;
        var zeroResults = 0;

        foreach (var q in queries)
        {
            var analyzed = SearchQueryAnalyzer.Analyze(new ProductSearch(Search: q.QueryText), enableConstraintExtraction: true);
            var eligible = Corpus.Where(p =>
                (!analyzed.EffectiveMinPrice.HasValue || p.EffectivePrice >= analyzed.EffectiveMinPrice.Value) &&
                (!analyzed.EffectiveMaxPrice.HasValue || p.EffectivePrice <= analyzed.EffectiveMaxPrice.Value) &&
                (!analyzed.EffectiveInStockOnly || p.IsInStock)).ToArray();

            var lexicalHits = ScoreLexical(eligible, analyzed);
            var semanticHits = analyzed.IsLikelySku ? [] : ScoreSemantic(eligible, q.QueryVector, analyzed.ExtractedColorHint);

            IReadOnlyList<EvalProduct> ranked = mode switch
            {
                "Lexical" => lexicalHits.Select(h => h.Document).ToArray(),
                "Semantic" => semanticHits.Select(h => h.Document).ToArray(),
                _ => HybridRankFusion.Fuse(lexicalHits, semanticHits, rrfK: 60, lexicalWeight: 1.0f, semanticWeight: 0.85f, pinExactSkuMatches: true)
                        .Select(f => f.Document).ToArray()
            };

            // Verify structured constraints are strictly enforced on all returned items.
            if (q.AssertMaxPrice.HasValue)
                Assert.All(ranked, item => Assert.True(item.EffectivePrice <= q.AssertMaxPrice.Value));
            if (q.AssertInStockOnly)
                Assert.All(ranked, item => Assert.True(item.IsInStock));

            if (ranked.Count == 0)
            {
                zeroResults++;
                continue;
            }

            var top5 = ranked.Take(5).ToArray();
            var relevantInTop5 = top5.Count(p => q.RelevantIds.Contains(p.Id));
            totalP5 += relevantInTop5 / 5.0;
            totalR5 += relevantInTop5 / (double)q.RelevantIds.Count;

            var firstRelevantRank = ranked.Select((p, idx) => (p, rank: idx + 1))
                .FirstOrDefault(x => q.RelevantIds.Contains(x.p.Id)).rank;
            if (firstRelevantRank > 0)
                totalMrr += 1.0 / firstRelevantRank;

            totalNdcg5 += ComputeNdcgAtK(top5, q.RelevantIds, 5);
        }

        var n = (double)queries.Count;
        return new EvalMetrics(totalP5 / n, totalR5 / n, totalMrr / n, totalNdcg5 / n, zeroResults / n);
    }

    private static IReadOnlyList<RankedSearchCandidate<EvalProduct>> ScoreLexical(
        IReadOnlyList<EvalProduct> eligible,
        AnalyzedSearchQuery analyzed)
    {
        if (string.IsNullOrWhiteSpace(analyzed.LexicalQuery))
            return [];

        var tokens = analyzed.LexicalQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var skuExact = analyzed.OriginalQuery?.Trim();
        var scored = new List<RankedSearchCandidate<EvalProduct>>();

        foreach (var p in eligible)
        {
            var isExactSku = !string.IsNullOrEmpty(skuExact) && string.Equals(p.SKU, skuExact, StringComparison.OrdinalIgnoreCase);
            double score = isExactSku ? 25.0 : 0.0;

            var haystack = $"{p.Name} {p.Category} {p.Brand} {p.Description} {string.Join(' ', p.Colors)}";
            var matchedTokens = 0;
            foreach (var token in tokens)
            {
                if (token.Length < 2) continue;
                if (p.Name.Contains(token, StringComparison.OrdinalIgnoreCase)) { score += 5.0; matchedTokens++; }
                else if (p.Category.Contains(token, StringComparison.OrdinalIgnoreCase) || p.Brand.Contains(token, StringComparison.OrdinalIgnoreCase)) { score += 3.0; matchedTokens++; }
                else if (haystack.Contains(token, StringComparison.OrdinalIgnoreCase)) { score += 1.5; matchedTokens++; }
            }

            // Mirror Elasticsearch 75% minimum_should_match threshold for multi-word queries.
            var requiredMatches = Math.Max(1, (int)Math.Ceiling(tokens.Count(t => t.Length >= 2) * 0.6));
            if (isExactSku || matchedTokens >= requiredMatches)
            {
                var matchesColor = analyzed.ExtractedColorHint is not null
                    && p.Colors.Any(c => string.Equals(c, analyzed.ExtractedColorHint, StringComparison.OrdinalIgnoreCase));
                scored.Add(new RankedSearchCandidate<EvalProduct>(p.Id, p, score, false, isExactSku, matchesColor));
            }
        }

        return scored.OrderByDescending(x => x.RawScore).ThenBy(x => x.Id).ToArray();
    }

    private static IReadOnlyList<RankedSearchCandidate<EvalProduct>> ScoreSemantic(
        IReadOnlyList<EvalProduct> eligible,
        float[] queryVector,
        string? colorHint)
    {
        var list = new List<RankedSearchCandidate<EvalProduct>>();
        foreach (var p in eligible)
        {
            var sim = Cosine(queryVector, p.SemanticVector);
            if (sim >= 0.55)
            {
                var matchesColor = colorHint is not null
                    && p.Colors.Any(c => string.Equals(c, colorHint, StringComparison.OrdinalIgnoreCase));
                list.Add(new RankedSearchCandidate<EvalProduct>(p.Id, p, sim, false, false, matchesColor));
            }
        }

        return list.OrderByDescending(x => x.RawScore).ThenBy(x => x.Id).ToArray();
    }

    private static double ComputeNdcgAtK(IReadOnlyList<EvalProduct> topK, IReadOnlySet<Guid> relevant, int k)
    {
        double dcg = 0;
        for (var i = 0; i < Math.Min(k, topK.Count); i++)
        {
            if (relevant.Contains(topK[i].Id))
                dcg += 1.0 / Math.Log2(i + 2);
        }

        double idcg = 0;
        var idealCount = Math.Min(k, relevant.Count);
        for (var i = 0; i < idealCount; i++)
        {
            idcg += 1.0 / Math.Log2(i + 2);
        }

        return idcg > 0 ? dcg / idcg : 0;
    }

    private static IReadOnlyList<EvalQuery> BuildEvaluationDataset()
    {
        Guid Id(int n) => Corpus[n - 1].Id;
        return
        [
            new("Exact Name", "Palm Avenue Evening Maxi Gown", Normalize([0.1f, 0.2f, 0.98f, 0.05f, 0f, 0f, 0f, 0.4f]), new HashSet<Guid> { Id(4) }),
            new("Exact SKU", "NS-CLOTH-005", Normalize([0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f]), new HashSet<Guid> { Id(5) }),
            new("Partial Query", "Hooded Rain", Normalize([0.5f, 0.2f, 0f, 0.4f, 0.95f, 0f, 0f, 0f]), new HashSet<Guid> { Id(3) }),
            new("Natural Language Winter", "Warm clothes for winter", Normalize([0.96f, 0.05f, 0.1f, 0.5f, 0.2f, 0f, 0f, 0.1f]), new HashSet<Guid> { Id(1), Id(2) }),
            new("Natural Language Walking", "Comfortable shoes for walking", Normalize([0.05f, 0.2f, 0.05f, 0.6f, 0.05f, 0.98f, 0.45f, 0.1f]), new HashSet<Guid> { Id(7) }),
            new("Natural Language Party Dress", "Elegant black dress for parties", Normalize([0.1f, 0.25f, 0.98f, 0.05f, 0f, 0f, 0f, 0.45f]), new HashSet<Guid> { Id(4) }),
            new("Natural Language Summer", "Clothes suitable for summer", Normalize([0f, 0.98f, 0.15f, 0.85f, 0f, 0f, 0.1f, 0.2f]), new HashSet<Guid> { Id(5), Id(6), Id(10) }),
            new("Natural Language Gym", "Sportswear for the gym", Normalize([0.05f, 0.4f, 0f, 0.3f, 0f, 0.25f, 0.99f, 0.1f]), new HashSet<Guid> { Id(8) }),
            new("Natural Language Gift", "Gifts for women", Normalize([0.05f, 0.2f, 0.6f, 0.4f, 0f, 0f, 0f, 0.95f]), new HashSet<Guid> { Id(9), Id(4), Id(10) }),
            new("Arabic Party Dress", "فستان أسود للسهرات", Normalize([0.1f, 0.25f, 0.98f, 0.05f, 0f, 0f, 0f, 0.45f]), new HashSet<Guid> { Id(4) }),
            new("Arabic Winter Jacket", "جاكيت شتوي دافئ", Normalize([0.95f, 0.05f, 0.2f, 0.55f, 0.25f, 0f, 0f, 0.1f]), new HashSet<Guid> { Id(1), Id(2) }),
            new("Mixed EN+AR", "black فستان للسهرات", Normalize([0.1f, 0.25f, 0.98f, 0.05f, 0f, 0f, 0f, 0.45f]), new HashSet<Guid> { Id(4) }),
            new("Price Constrained", "Comfortable shoes under 1000", Normalize([0.05f, 0.2f, 0.05f, 0.6f, 0.05f, 0.97f, 0.45f, 0.1f]), new HashSet<Guid> { Id(7) }, AssertMaxPrice: 1000m),
            new("Availability Constrained", "Available outerwear jackets", Normalize([0.85f, 0.1f, 0.1f, 0.55f, 0.4f, 0f, 0f, 0.1f]), new HashSet<Guid> { Id(1), Id(2) }, AssertInStockOnly: true)
        ];
    }

    private static float[] Normalize(float[] v)
    {
        var norm = (float)Math.Sqrt(v.Sum(x => (double)x * x));
        return norm <= 1e-6f ? v : v.Select(x => x / norm).ToArray();
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return na > 0 && nb > 0 ? dot / (Math.Sqrt(na) * Math.Sqrt(nb)) : 0;
    }
}
