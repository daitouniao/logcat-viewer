namespace Next.Interop;

/// <summary>
/// 标记读写面（design D1）：由 core 源句柄实现，测试可用假实现。
/// 坐标一律为源文件行号（0 基），越界按参数错误抛出。
/// </summary>
public interface IMarkStore
{
    /// <summary>当前标记总数。</summary>
    ulong MarkCount();

    /// <summary>下一个标记（严格排他）；无结果返回 false 并置 row = -1。</summary>
    bool TryNextMark(long anchor, out long row);

    /// <summary>上一个标记（严格排他）；无结果返回 false 并置 row = -1。</summary>
    bool TryPrevMark(long anchor, out long row);

    /// <summary>标记一行：幂等。</summary>
    void Mark(uint row);

    /// <summary>取消一行标记：幂等。</summary>
    void Unmark(uint row);

    /// <summary>清空全部标记（含持久化存储）；空集合时幂等无副作用。</summary>
    void Clear();

    /// <summary>
    /// 批量读取逐行标记状态：一字节一行（0/1），返回实际写入行数。
    /// </summary>
    int GetMarkBits(long start, Span<byte> destination);
}
