using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 进度快照的展示归一（design D3）：阶段映射到本地化键，百分比按整数向下取整。
/// 总量缺失或为 0 时百分比为 null（只展示阶段）。
/// </summary>
internal sealed record LoadProgressView(string StageKey, int? Percent, long? ReceivedBytes = null)
{
    public const string StageOpening = "Stage.Opening";
    public const string StageSpooling = "Stage.Spooling";
    public const string StageIndexing = "Stage.Indexing";
    public const string StageDecoding = "Stage.Decoding";
    public const string StageCapturing = "Stage.Capturing";
    public const string StageDraining = "Stage.Draining";
    public const string StageUnknown = "Stage.Unknown";

    /// <summary>追逐态（实收超过总量）期间是否改显字节数。</summary>
    public bool Growing => ReceivedBytes is not null;

    /// <summary>
    /// 归一进度快照。<paramref name="proxy"/> 为真时（经文件代理拉取）：
    /// 拉取阶段占 0–50%，拉取后的索引 / 解码等阶段占 50–100%，跨阶段不回落 0；
    /// 拉取中实收超过总量时百分比驻留 50 并携带已接收字节数。
    /// </summary>
    public static LoadProgressView From(LogcoreProgress progress, bool proxy = false)
    {
        var stageKey = progress.Stage switch
        {
            "Opening" => StageOpening,
            "Spooling" => StageSpooling,
            "Indexing" => StageIndexing,
            "Decoding" => StageDecoding,
            "Capturing" => StageCapturing,
            "Draining" => StageDraining,
            _ => StageUnknown,
        };

        if (progress.Stage == "Spooling")
        {
            if (progress.Total is { } spoolTotal && spoolTotal > 0)
            {
                if (progress.Value > spoolTotal)
                {
                    return new LoadProgressView(stageKey, 50, (long)progress.Value);
                }
                var ratio = (double)progress.Value / spoolTotal * 50d;
                return new LoadProgressView(stageKey, (int)Math.Floor(Math.Clamp(ratio, 0d, 50d)));
            }
            return new LoadProgressView(stageKey, null);
        }

        if (proxy && progress.Stage != "Opening")
        {
            if (progress.Total is { } total && total > 0)
            {
                var ratio = (double)progress.Value / total * 50d;
                return new LoadProgressView(
                    stageKey, (int)Math.Clamp(50 + Math.Floor(Math.Clamp(ratio, 0d, 50d)), 50d, 100d));
            }
            return new LoadProgressView(stageKey, 50);
        }

        int? percent = null;
        if (progress.Total is { } plainTotal && plainTotal > 0)
        {
            var ratio = (double)progress.Value / plainTotal * 100d;
            percent = (int)Math.Floor(Math.Clamp(ratio, 0d, 100d));
        }
        return new LoadProgressView(stageKey, percent);
    }
}
