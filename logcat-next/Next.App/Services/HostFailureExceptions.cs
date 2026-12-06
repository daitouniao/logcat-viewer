namespace Next.App.Services;

/// <summary>
/// 查询开启前置条件不满足：尚未装载任何日志源（文件源与采集源皆无）。
/// 呈现面按键取专属本地化文案，不透传内部异常消息（design D4）。
/// </summary>
public sealed class SourceNotLoadedException : Exception
{
    public SourceNotLoadedException()
        : base("no log source loaded (neither file source nor capture source)")
    {
    }
}

/// <summary>
/// 查询句柄能力不满足：当前源句柄不支持统计所需的聚合 / 崩溃清单读面。
/// 呈现面按键取专属本地化文案，不透传内部异常消息（design D4）。
/// </summary>
public sealed class QueryHandleUnsupportedException : Exception
{
    public QueryHandleUnsupportedException()
        : base("query handle does not support aggregation / crash list reads")
    {
    }
}

/// <summary>
/// 采集引擎失败（启动受理失败或采集期终止错误）：<see cref="Detail"/> 为引擎给出的原始原因
/// （错误码 + path/osError），呈现面用本地化引导语加原文，不翻译系统原因（spec next/adb-capture）。
/// </summary>
public sealed class CaptureEngineFailureException : Exception
{
    public CaptureEngineFailureException(string detail, Exception? inner = null)
        : base(detail, inner) => Detail = detail;

    /// <summary>可直接呈现的原始原因（引擎错误码与系统错误原文）。</summary>
    public string Detail { get; }
}
