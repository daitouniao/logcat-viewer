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
