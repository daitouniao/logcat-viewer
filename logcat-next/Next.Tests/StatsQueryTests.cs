using Xunit;
using Next.App.Services;
using Next.Interop;

namespace Next.Tests;

/// <summary>
/// 统计取数服务（tasks 2.2）：口径载荷传递、请求形状、失败路径句柄释放、解析容错。
/// 用假查询源，不依赖真实 dll（互操作契约由 StatsInteropTests 把关）。
/// </summary>
public class StatsQueryTests
{
    sealed class FakeQuerySource : IQueryStatsSource, IDisposable
    {
        public List<string> AggregateRequests { get; } = [];
        public List<string> CrashRequests { get; } = [];
        public int Disposed { get; private set; }
        public bool ThrowOnAggregate { get; set; }
        public bool ThrowOnCrashes { get; set; }

        public string Aggregate(string requestJson)
        {
            AggregateRequests.Add(requestJson);
            if (ThrowOnAggregate)
            {
                throw new InvalidOperationException("aggregate failed");
            }
            return DistributionJson;
        }

        public string Crashes(string requestJson)
        {
            CrashRequests.Add(requestJson);
            if (ThrowOnCrashes)
            {
                throw new InvalidOperationException("crashes failed");
            }
            return CrashesJson;
        }

        public void Dispose() => Disposed++;

        public const string DistributionJson =
            """{"items":[{"value":"Alpha","count":3},{"missing":true,"count":1}],"totalDistinct":7,"truncated":true}""";

        public const string CrashesJson =
            """{"items":[{"row":5,"kind":2,"exceptionType":"java.lang.IllegalStateException","packageName":"com.demo","pid":123,"tid":456}],"total":2,"truncated":false}""";
    }

    [Fact]
    public void Fetch_UsesScopePayload_And_RequestShape()
    {
        var source = new FakeQuerySource();
        var opened = new List<string>();
        var service = new StatsQueryService(payload =>
        {
            opened.Add(payload);
            return source;
        });

        var snapshot = service.Fetch(new StatsScope("""{"msg":{}}"""), "tag", [1, 3], 25, 100);

        Assert.Equal(["""{"msg":{}}"""], opened);   // 口径载荷直接传给查询开启
        var request = System.Text.Json.JsonDocument.Parse(source.CrashRequests.Single()).RootElement;
        Assert.Equal(2, request.GetProperty("crashKinds").GetArrayLength());
        Assert.Equal(1, request.GetProperty("crashKinds")[0].GetInt32());
        Assert.Equal(100, request.GetProperty("limit").GetInt32());
        var aggregate = System.Text.Json.JsonDocument.Parse(source.AggregateRequests.Single()).RootElement;
        Assert.Equal("tag", aggregate.GetProperty("dimension").GetString());
        Assert.Equal(25, aggregate.GetProperty("topN").GetInt32());

        // 响应解析：缺失项标记、截断标记、崩溃字段与空值
        Assert.True(snapshot.Distribution.Truncated);
        Assert.Equal(7ul, snapshot.Distribution.TotalDistinct);
        Assert.True(snapshot.Distribution.Items[1].Missing);
        Assert.Equal(2, snapshot.Crashes.Items[0].Kind);
        Assert.Equal("com.demo", snapshot.Crashes.Items[0].PackageName);
        Assert.Equal(123ul, snapshot.Crashes.Items[0].Pid);
        Assert.Equal(456ul, snapshot.Crashes.Items[0].Tid);
    }

    [Fact]
    public void Fetch_FullScope_UsesEmptyConditions()
    {
        var source = new FakeQuerySource();
        var opened = new List<string>();
        var service = new StatsQueryService(payload =>
        {
            opened.Add(payload);
            return source;
        });
        service.Fetch(new StatsScope(null), "level", [], LogcoreStats.DefaultTopN, LogcoreStats.DefaultCrashLimit);

        Assert.Equal(["{}"], opened);   // 全量口径 = 空条件查询
        var aggregate = System.Text.Json.JsonDocument.Parse(source.AggregateRequests.Single()).RootElement;
        Assert.Equal("level", aggregate.GetProperty("dimension").GetString());
        var request = System.Text.Json.JsonDocument.Parse(source.CrashRequests.Single()).RootElement;
        Assert.Equal(0, request.GetProperty("crashKinds").GetArrayLength());
    }

    /// <summary>聚合 / 清单失败：句柄仍释放，异常传播。</summary>
    [Fact]
    public void Fetch_Disposes_OnSuccess_And_Failure()
    {
        var source = new FakeQuerySource();
        var service = new StatsQueryService(_ => source);
        service.Fetch(new StatsScope(null), "level", []);
        Assert.Equal(1, source.Disposed);

        var failing = new FakeQuerySource { ThrowOnAggregate = true };
        Assert.Throws<InvalidOperationException>(
            () => new StatsQueryService(_ => failing).Fetch(new StatsScope(null), "level", []));
        Assert.Equal(1, failing.Disposed);

        var failingCrashes = new FakeQuerySource { ThrowOnCrashes = true };
        Assert.Throws<InvalidOperationException>(
            () => new StatsQueryService(_ => failingCrashes).Fetch(new StatsScope(null), "level", []));
        Assert.Equal(1, failingCrashes.Disposed);
    }

    /// <summary>解析容错：缺字段按零值处理，kind 缺失为未知编码。</summary>
    [Fact]
    public void Parse_ToleratesMissingFields()
    {
        var dist = LogcoreStats.ParseDistribution("""{"items":[{"value":"A","count":2}]}""");
        Assert.Equal(0ul, dist.TotalDistinct);
        Assert.False(dist.Truncated);

        var crashes = LogcoreStats.ParseCrashList(
            """{"items":[{"row":3},{"row":4,"kind":9}]}""");
        Assert.Equal(2, crashes.Items.Count);
        Assert.Equal(-1, crashes.Items[0].Kind);
        Assert.Null(crashes.Items[0].PackageName);
        Assert.Null(crashes.Items[0].Pid);
        Assert.Equal(9, crashes.Items[1].Kind);
    }
}
