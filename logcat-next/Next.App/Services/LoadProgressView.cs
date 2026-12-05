using Next.Interop;

namespace Next.App.Services;

/// <summary>
/// 进度快照的展示归一（design D3）：阶段映射到本地化键，百分比按整数向下取整。
/// 总量缺失或为 0 时百分比为 null（只展示阶段）。
/// </summary>
internal sealed record LoadProgressView(string StageKey, int? Percent)
{
    public const string StageOpening = "Stage.Opening";
    public const string StageSpooling = "Stage.Spooling";
    public const string StageIndexing = "Stage.Indexing";
    public const string StageDecoding = "Stage.Decoding";
    public const string StageCapturing = "Stage.Capturing";
    public const string StageDraining = "Stage.Draining";
    public const string StageUnknown = "Stage.Unknown";

    public static LoadProgressView From(LogcoreProgress progress)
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

        int? percent = null;
        if (progress.Total is { } total && total > 0)
        {
            var ratio = (double)progress.Value / total * 100d;
            percent = (int)Math.Floor(Math.Clamp(ratio, 0d, 100d));
        }
        return new LoadProgressView(stageKey, percent);
    }
}
