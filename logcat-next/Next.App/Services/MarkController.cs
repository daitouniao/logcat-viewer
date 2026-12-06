using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 画布与视图模型读取标记状态的读面（design D3）：画布只读，不感知具体控制层实现。
/// </summary>
public interface IMarkView
{
    /// <summary>标记集合变化（打标 / 取消）后触发；回调在 UI 线程。</summary>
    event Action? Changed;

    /// <summary>当前源的标记总数。</summary>
    ulong Count { get; }

    /// <summary>
    /// 给定源文件行号是否已标记：源可用时读实时位，源不可用 / 异常时回退页快照。
    /// </summary>
    bool IsMarked(long docRow, bool pageFlag);
}

/// <summary>
/// 标记控制层（design D1）：把读取、写入、计数与源级导航收在一个薄层，
/// 宿主不保存标记集合。所有公开成员在 UI 线程调用；标记方法不经取页串行门。
/// </summary>
public sealed class MarkController : IMarkView
{
    readonly IMarkStore _store;

    public MarkController(IMarkStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Count = store.MarkCount();
    }

    public event Action? Changed;

    public ulong Count { get; private set; }

    /// <summary>渲染路径：读实时位；源异常（释放竞态等）时按页快照降级，不打断绘制。</summary>
    public bool IsMarked(long docRow, bool pageFlag)
    {
        if (docRow < 0 || docRow > uint.MaxValue)
        {
            return pageFlag;
        }
        try
        {
            Span<byte> bits = stackalloc byte[1];
            return _store.GetMarkBits(docRow, bits) == 1 && bits[0] != 0;
        }
        catch (Exception)
        {
            return pageFlag;
        }
    }

    /// <summary>切换标记并刷新计数；返回切换后的状态（true = 已标记）。异常不吞。</summary>
    public bool Toggle(long docRow)
    {
        if (docRow < 0 || docRow > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(docRow));
        }
        var row = (uint)docRow;
        var marked = !ReadBit(docRow);
        if (marked)
        {
            _store.Mark(row);
        }
        else
        {
            _store.Unmark(row);
        }
        Count = _store.MarkCount();
        Changed?.Invoke();
        return marked;
    }

    /// <summary>
    /// 清空全部标记并刷新计数（design D13）：底层失败时异常不吞、会话内标记与计数保持不变。
    /// </summary>
    public void Clear()
    {
        _store.Clear();
        Count = _store.MarkCount();
        Changed?.Invoke();
    }

    /// <summary>下一条标记（源文件行号）；没有返回 -1。异常不吞。</summary>
    public long TryNext(long anchor) => _store.TryNextMark(anchor, out var row) ? row : -1;

    /// <summary>上一条标记（源文件行号）；没有返回 -1。异常不吞。</summary>
    public long TryPrev(long anchor) => _store.TryPrevMark(anchor, out var row) ? row : -1;

    bool ReadBit(long docRow)
    {
        Span<byte> bits = stackalloc byte[1];
        if (_store.GetMarkBits(docRow, bits) != 1)
        {
            throw new InvalidOperationException("标记状态读取失败");
        }
        return bits[0] != 0;
    }
}
