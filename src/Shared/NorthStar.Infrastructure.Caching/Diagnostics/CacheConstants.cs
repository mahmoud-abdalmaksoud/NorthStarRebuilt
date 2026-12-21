namespace NorthStar.Infrastructure.Caching.Diagnostics;

public static class CacheOutcomes
{
    public const string L1Hit = "L1_HIT";
    public const string L2Hit = "L2_HIT";
    public const string CacheMiss = "CACHE_MISS";
    public const string DatabaseFetch = "DATABASE_FETCH";
    public const string StampedeJoin = "STAMPEDE_JOIN";
    public const string CacheBypass = "CACHE_BYPASS";
    public const string CacheError = "CACHE_ERROR";
    public const string CacheInvalidated = "CACHE_INVALIDATED";
    public const string SourceUnknown = "SOURCE_UNKNOWN";
}

public static class CacheSources
{
    public const string L1Memory = "L1_MEMORY";
    public const string L2Redis = "L2_REDIS";
    public const string SqlServer = "SQL_SERVER";
    public const string StampedeLeader = "STAMPEDE_LEADER";
    public const string Unknown = "UNKNOWN";
}

public static class CacheLevels
{
    public const string L1 = "L1";
    public const string L2 = "L2";
    public const string Origin = "ORIGIN";
    public const string None = "NONE";
}
