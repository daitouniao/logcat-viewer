using Next.Interop;

namespace Next.App.Services;

/// <summary>一次统计取数的完整快照：分布（单维度）与崩溃清单。</summary>
public sealed record StatsSnapshot(StatsDistribution Distribution, StatsCrashList Crashes);

/// <summary>统计取数口径：null 载荷 = 全量文档（空条件查询）；非 null = 已生效过滤条件的载荷。</summary>
public sealed record StatsScope(string? Payload);

/// <summary>统计取数读面（测试 seam：假实现可控制完成时点验证 latest-wins）。</summary>
public interface IStatsFetchService
{
    StatsSnapshot Fetch(
        StatsScope scope,
        string dimension,
        IReadOnlyCollection<int> crashKinds,
        int topN,
        int crashLimit);
}

/// <summary>
/// 统计取数服务（design D2）：每次取数自持短生命周期查询——开启（口径载荷）→ 聚合 + 清单 →
/// 释放句柄，同步完成后句柄即弃；失败保证句柄释放。开启与读取为同步调用，由调用方放到后台线程。
/// </summary>
public sealed class StatsQueryService(Func<string, IQueryStatsSource> openQuery) : IStatsFetchService
{
    /// <summary>
    /// 按口径取一次统计快照。crashKinds 为空表示不按类别筛选。
    /// 任一步失败抛异常（引擎错误 / JSON 解析失败），句柄已释放。
    /// </summary>
    public StatsSnapshot Fetch(
        StatsScope scope,
        string dimension,
        IReadOnlyCollection<int> crashKinds,
        int topN = LogcoreStats.DefaultTopN,
        int crashLimit = LogcoreStats.DefaultCrashLimit)
    {
        var query = openQuery(scope.Payload ?? "{}");
        try
        {
            var distribution = LogcoreStats.ParseDistribution(
                query.Aggregate(LogcoreStats.AggregateRequest(dimension, topN)));
            var crashes = LogcoreStats.ParseCrashList(
                query.Crashes(LogcoreStats.CrashesRequest(crashKinds, crashLimit)));
            return new StatsSnapshot(distribution, crashes);
        }
        finally
        {
            // 开启成功即拥有句柄：成功 / 失败路径（引擎错误、解析失败）都必须释放
            if (query is IDisposable disposable)
            {
                try { disposable.Dispose(); } catch { /* 释放失败不影响结果或失败传播 */ }
            }
        }
    }
}
