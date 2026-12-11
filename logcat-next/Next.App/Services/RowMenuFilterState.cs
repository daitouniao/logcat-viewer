namespace Next.App.Services;

/// <summary>行右键过滤动作的维度（design D5）：三个维度各自整段替换文本。</summary>
public enum RowMenuFilterDimension
{
    Tag,
    Pid,
    Tid,
}

/// <summary>
/// 行右键过滤动作涉及的三维条件（design D5）：动作 = 整段替换该维度文本 + 清除该维度排除开关，
/// 组合方式与大小写、其余维度一概原样保留。纯值语义，便于单测；调用方按字段回写，
/// 未涉及维度写入等值即无副作用（不重复调度、不重复查询）。
/// </summary>
public sealed record RowMenuFilterState(
    string TagText,
    FilterTextOptions TagOptions,
    string PidText,
    bool PidExclude,
    string TidText,
    bool TidExclude)
{
    /// <summary>三维皆空的缺省态。</summary>
    public static readonly RowMenuFilterState Empty =
        new("", FilterTextOptions.Default, "", false, "", false);

    /// <summary>该维度替换取值并清除排除开关；其余维度与组合方式 / 大小写不动。</summary>
    public RowMenuFilterState Replace(RowMenuFilterDimension dimension, string value) => dimension switch
    {
        RowMenuFilterDimension.Tag => this with
        {
            TagText = value,
            TagOptions = TagOptions with { Exclude = false },
        },
        RowMenuFilterDimension.Pid => this with { PidText = value, PidExclude = false },
        RowMenuFilterDimension.Tid => this with { TidText = value, TidExclude = false },
        _ => this,
    };
}
