namespace Next.Interop;

/// <summary>
/// 视图行供给（design D1）：全量视图与命中视图同形的只读读面。
/// 视图行号的含义由实现决定——全量视图为文档行号，命中视图为结果集序号；
/// 行记录本身始终携带真实文档行号，画面与详情无需换算。
/// </summary>
public interface IViewRowSource
{
    /// <summary>视图总行数（滚动范围与`Ctrl+End`的依据）。</summary>
    ulong TotalRows { get; }

    /// <summary>存在取数失败的页（复制整体失败判定用）。</summary>
    bool HasFailedPages { get; }

    /// <summary>页数据变化（新页就绪）；回调已在 UI 线程。</summary>
    event Action? Changed;

    /// <summary>取视图行；页未就绪时返回 null 并发起后台请求。</summary>
    LogcorePageRow? TryGetRow(long index);

    /// <summary>只读缓存取行，缺页时不发起请求。</summary>
    LogcorePageRow? TryGetCachedRow(long index);

    /// <summary>预取覆盖 [start, start+count) 的页。</summary>
    void Prefetch(long start, int count);

    /// <summary>按行区间取行（复制用）；任一行取不到返回 null。</summary>
    Task<LogcorePageRow[]?> FetchRangeAsync(long start, long count);
}
