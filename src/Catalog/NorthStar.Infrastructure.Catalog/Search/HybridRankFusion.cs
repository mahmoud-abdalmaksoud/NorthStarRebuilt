namespace NorthStar.Infrastructure.Catalog.Search;

internal enum HybridMatchOrigin
{
    LexicalOnly = 1,
    SemanticOnly = 2,
    Both = 3
}

internal sealed record RankedSearchCandidate<T>(
    Guid Id,
    T Document,
    double RawScore,
    bool IsFeatured,
    bool IsExactSkuMatch = false,
    bool MatchesColorHint = false);

internal sealed record FusedSearchCandidate<T>(
    Guid Id,
    T Document,
    double FusedScore,
    int? LexicalRank,
    int? SemanticRank,
    HybridMatchOrigin Origin,
    bool IsExactSkuMatch,
    bool IsFeatured);

/// <summary>
/// Scale-invariant Weighted Reciprocal Rank Fusion (Weighted RRF) compatible with Elasticsearch Basic license.
/// Combines ranked lexical (BM25) and semantic (kNN) lists while protecting exact SKU matches and
/// gently prioritizing color-aligned candidates for natural-language color intent.
/// </summary>
internal static class HybridRankFusion
{
    public static IReadOnlyList<FusedSearchCandidate<T>> Fuse<T>(
        IReadOnlyList<RankedSearchCandidate<T>> lexicalHits,
        IReadOnlyList<RankedSearchCandidate<T>> semanticHits,
        int rrfK = 60,
        float lexicalWeight = 1.0f,
        float semanticWeight = 0.85f,
        bool pinExactSkuMatches = true)
    {
        ArgumentNullException.ThrowIfNull(lexicalHits);
        ArgumentNullException.ThrowIfNull(semanticHits);

        if (rrfK < 1)
            rrfK = 60;

        var merged = new Dictionary<Guid, MutableEntry<T>>(lexicalHits.Count + semanticHits.Count);

        for (var i = 0; i < lexicalHits.Count; i++)
        {
            var hit = lexicalHits[i];
            var rank = i + 1;
            var contribution = lexicalWeight / (double)(rrfK + rank);

            if (!merged.TryGetValue(hit.Id, out var entry))
            {
                entry = new MutableEntry<T>(hit.Id, hit.Document, hit.IsFeatured);
                merged[hit.Id] = entry;
            }

            entry.LexicalRank = rank;
            entry.Score += contribution;
            entry.IsExactSkuMatch |= hit.IsExactSkuMatch;
            entry.MatchesColorHint |= hit.MatchesColorHint;
        }

        for (var i = 0; i < semanticHits.Count; i++)
        {
            var hit = semanticHits[i];
            var rank = i + 1;
            var contribution = semanticWeight / (double)(rrfK + rank);

            if (!merged.TryGetValue(hit.Id, out var entry))
            {
                entry = new MutableEntry<T>(hit.Id, hit.Document, hit.IsFeatured);
                merged[hit.Id] = entry;
            }

            entry.SemanticRank = rank;
            entry.Score += contribution;
            entry.MatchesColorHint |= hit.MatchesColorHint;
        }

        // Subtle alignment bonus for extracted color hints (e.g. "black jacket" prioritizes black products
        // without eliminating relevant results where color wasn't tagged on variants).
        var colorBonus = 0.15d * Math.Max(lexicalWeight, semanticWeight) / (rrfK + 1d);

        var results = new List<FusedSearchCandidate<T>>(merged.Count);
        foreach (var entry in merged.Values)
        {
            var totalScore = entry.Score + (entry.MatchesColorHint ? colorBonus : 0d);
            var origin = (entry.LexicalRank.HasValue, entry.SemanticRank.HasValue) switch
            {
                (true, true) => HybridMatchOrigin.Both,
                (true, false) => HybridMatchOrigin.LexicalOnly,
                _ => HybridMatchOrigin.SemanticOnly
            };

            results.Add(new FusedSearchCandidate<T>(
                entry.Id,
                entry.Document,
                totalScore,
                entry.LexicalRank,
                entry.SemanticRank,
                origin,
                entry.IsExactSkuMatch,
                entry.IsFeatured));
        }

        results.Sort((a, b) =>
        {
            if (pinExactSkuMatches && a.IsExactSkuMatch != b.IsExactSkuMatch)
                return b.IsExactSkuMatch.CompareTo(a.IsExactSkuMatch);

            var scoreCmp = b.FusedScore.CompareTo(a.FusedScore);
            if (scoreCmp != 0)
                return scoreCmp;

            var featuredCmp = b.IsFeatured.CompareTo(a.IsFeatured);
            if (featuredCmp != 0)
                return featuredCmp;

            return a.Id.CompareTo(b.Id);
        });

        return results;
    }

    private sealed class MutableEntry<T>(Guid id, T document, bool isFeatured)
    {
        public Guid Id { get; } = id;
        public T Document { get; } = document;
        public bool IsFeatured { get; } = isFeatured;
        public double Score { get; set; }
        public int? LexicalRank { get; set; }
        public int? SemanticRank { get; set; }
        public bool IsExactSkuMatch { get; set; }
        public bool MatchesColorHint { get; set; }
    }
}
