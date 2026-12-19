using logcat.Controls;
using logcat.Services;
using Xunit;

#pragma warning disable xUnit1031

namespace logcat.Tests;

/// <summary>
/// 受限路径的通道选择与失败分类（change device-file-read-fallback 任务 2.x / 4.x）。
/// 契约要点：
/// - 同步通道恒以 adbd 身份运行 → su 型 root 需中转，adbd 型 root 可直连；
/// - 非 root 的 run-as 走流式通道，流式不可用时退到固定候选目录中转；
/// - 无提权能力时直接失败并引导，不盲试直连；
/// - 失败分类依据设备端输出文本（预检阶段的输出）。
/// 文案断言用 <see cref="LangScope"/> 在 InZh / InEn 下各断言一遍（本地 zh / CI en 均成立）。
/// </summary>
[Collection(LangCollection.Name)]
public class TransferChannelPolicyTests
{
    const string Restricted = "/data/data/com.example.app/files/notes.txt";

    // ── 通道选择 ──

    [Theory]
    [InlineData(TransferIdentity.None)]
    [InlineData(TransferIdentity.Su)]
    [InlineData(TransferIdentity.Adbd)]
    [InlineData(TransferIdentity.RunAs)]
    public void Decide_同步直达路径_任何身份都走同步通道(TransferIdentity identity)
    {
        foreach (var path in new[] { "/sdcard/a.log", "/storage/emulated/0/a.log", "/data/local/tmp/a.log" })
        {
            Assert.Equal(TransferChannel.SyncDirect,
                TransferChannelPolicy.Decide(TransferDirection.Read, path, identity, streamAvailable: true));
            Assert.Equal(TransferChannel.SyncDirect,
                TransferChannelPolicy.Decide(TransferDirection.Write, path, identity, streamAvailable: false));
        }
    }

    [Fact]
    public void Decide_su型root_受限路径走中转加同步通道()
    {
        // su 提得动 shell 命令，提不动恒为普通身份的 sync 服务 → 只能先中转
        Assert.Equal(TransferChannel.SyncRootRelay,
            TransferChannelPolicy.Decide(TransferDirection.Read, Restricted, TransferIdentity.Su, streamAvailable: true));
        Assert.Equal(TransferChannel.SyncRootRelay,
            TransferChannelPolicy.Decide(TransferDirection.Write, Restricted, TransferIdentity.Su, streamAvailable: true));
    }

    [Fact]
    public void Decide_adbd型root_受限路径直连同步通道()
    {
        // adbd 本身以 root 运行，sync 随之具备同等权限 → 中转多余
        Assert.Equal(TransferChannel.SyncAdbdDirect,
            TransferChannelPolicy.Decide(TransferDirection.Read, Restricted, TransferIdentity.Adbd, streamAvailable: false));
        Assert.Equal(TransferChannel.SyncAdbdDirect,
            TransferChannelPolicy.Decide(TransferDirection.Write, Restricted, TransferIdentity.Adbd, streamAvailable: false));
    }

    [Fact]
    public void Decide_runAs_流式可用时首选流式()
    {
        Assert.Equal(TransferChannel.Stream,
            TransferChannelPolicy.Decide(TransferDirection.Read, Restricted, TransferIdentity.RunAs, streamAvailable: true));
        Assert.Equal(TransferChannel.Stream,
            TransferChannelPolicy.Decide(TransferDirection.Write, Restricted, TransferIdentity.RunAs, streamAvailable: true));
    }

    [Fact]
    public void Decide_runAs_流式不可用时退到兜底中转()
    {
        Assert.Equal(TransferChannel.RelayFallback,
            TransferChannelPolicy.Decide(TransferDirection.Read, Restricted, TransferIdentity.RunAs, streamAvailable: false));
        Assert.Equal(TransferChannel.RelayFallback,
            TransferChannelPolicy.Decide(TransferDirection.Write, Restricted, TransferIdentity.RunAs, streamAvailable: false));
    }

    [Fact]
    public void Decide_无提权能力_直接失败不盲试直连()
    {
        Assert.Equal(TransferChannel.DirectFailure,
            TransferChannelPolicy.Decide(TransferDirection.Read, Restricted, TransferIdentity.None, streamAvailable: true));
        Assert.Equal(TransferChannel.DirectFailure,
            TransferChannelPolicy.Decide(TransferDirection.Write, Restricted, TransferIdentity.None, streamAvailable: true));
    }

    [Fact]
    public void 兜底候选目录_按固定顺序且不可配置()
    {
        Assert.Equal(["/data/local/tmp", "/sdcard/Download"], TransferChannelPolicy.FallbackRelayDirs);
    }

    // ── 失败分类 ──

    [Fact]
    public void Classify_按设备端文本判定类别()
    {
        Assert.Equal(TransferFailure.PackageNotDebuggable,
            TransferFailureClassifier.Classify("run-as: package not debuggable: com.example.app"));
        Assert.Equal(TransferFailure.NotFound,
            TransferFailureClassifier.Classify("ls: /data/data/com.example.app/x: No such file or directory"));
        Assert.Equal(TransferFailure.PermissionDenied,
            TransferFailureClassifier.Classify("cp: bad '/sdcard/Download/x': Permission denied"));
        Assert.Equal(TransferFailure.PermissionDenied,
            TransferFailureClassifier.Classify("touch: '/data/local/tmp/x': Operation not permitted"));
        Assert.Equal(TransferFailure.DeviceError,
            TransferFailureClassifier.Classify("cat: unexpected end of file"));
        Assert.Equal(TransferFailure.DeviceError,
            TransferFailureClassifier.Classify(""));
    }

    [Fact]
    public void Classify_不可调试优先于权限拒绝()
    {
        // run-as 的报错里可能同时出现两类特征，判定顺序不能反
        var text = "run-as: package not debuggable: com.example.app\nPermission denied";
        Assert.Equal(TransferFailure.PackageNotDebuggable, TransferFailureClassifier.Classify(text));
    }

    // ── 命令构造与字节折算 ──

    [Fact]
    public void 流式命令_按runAs身份逐参数拼接()
    {
        // adb 的 exec 服务不经设备 shell，而是逐参数转义后执行；
        // 整条命令塞进单个参数会被当成一个词（实测命令不生效）
        Assert.Equal(["run-as", "com.example.app", "cat", "/data/data/com.example.app/f"],
            DeviceFilePane.BuildStreamReadCommand("com.example.app", "/data/data/com.example.app/f"));
        Assert.Equal(["run-as", "com.example.app", "tee", "/data/data/com.example.app/f"],
            DeviceFilePane.BuildStreamWriteCommand("com.example.app", "/data/data/com.example.app/f"));
    }

    [Fact]
    public void 流式命令_路径含空格与单引号时保持为单个参数()
    {
        var args = DeviceFilePane.BuildStreamReadCommand("com.example.app", "/data/data/com.example.app/a b'c.txt");
        Assert.Equal(4, args.Length);
        Assert.Equal("/data/data/com.example.app/a b'c.txt", args[3]);
    }

    [Fact]
    public void 字节折算_分母取列表已知大小()
    {
        var progress = new RecordingProgress();
        DeviceFilePane.ReportStreamBytes(progress, 512, 1024);
        Assert.Single(progress.Events);
        Assert.Equal(50.0, progress.Events[0].pct);
    }

    [Fact]
    public void 字节折算_分母不可知时按不确定态()
    {
        var progress = new RecordingProgress();
        DeviceFilePane.ReportStreamBytes(progress, 512, null);
        Assert.Single(progress.Events);
        Assert.True(double.IsNaN(progress.Events[0].pct));

        var zero = new RecordingProgress();
        DeviceFilePane.ReportStreamBytes(zero, 512, 0);
        Assert.True(double.IsNaN(zero.Events[0].pct));
    }

    [Fact]
    public void 字节折算_超出分母时不超过100()
    {
        var progress = new RecordingProgress();
        DeviceFilePane.ReportStreamBytes(progress, 2048, 1024);
        Assert.Equal(100.0, progress.Events[0].pct);
    }

    // ── 失败说明构造 ──

    [Fact]
    public void 失败说明_按类别给出可行动文案()
    {
        LangScope.InZh(() =>
        {
            var notDebuggable = DeviceFilePane.BuildFailure(
                "run-as: package not debuggable: com.example.app", Restricted, isWrite: false);
            Assert.IsType<PermissionException>(notDebuggable);
            Assert.Equal("该应用不可调试，run-as 不可用，需要 root 权限才能读取 " + Restricted,
                notDebuggable.Message);

            var notFound = DeviceFilePane.BuildFailure("No such file or directory", Restricted, isWrite: false);
            Assert.IsType<FileNotFoundException>(notFound);
            Assert.Equal("设备端文件不存在：" + Restricted, notFound.Message);

            var denied = DeviceFilePane.BuildFailure("Permission denied", Restricted, isWrite: true);
            Assert.IsType<PermissionException>(denied);
            Assert.Equal("写入 " + Restricted + " 需要 root 权限或进入 run-as 模式", denied.Message);
        });

        LangScope.InEn(() =>
        {
            var notDebuggable = DeviceFilePane.BuildFailure(
                "run-as: package not debuggable: com.example.app", Restricted, isWrite: false);
            Assert.IsType<PermissionException>(notDebuggable);
            Assert.Equal("That app is not debuggable, so run-as is unavailable; root privileges are required to read " + Restricted,
                notDebuggable.Message);

            var notFound = DeviceFilePane.BuildFailure("No such file or directory", Restricted, isWrite: false);
            Assert.IsType<FileNotFoundException>(notFound);
            Assert.Equal("File not found on device: " + Restricted, notFound.Message);

            var denied = DeviceFilePane.BuildFailure("Permission denied", Restricted, isWrite: true);
            Assert.IsType<PermissionException>(denied);
            Assert.Equal("Writing " + Restricted + " requires root privileges or run-as mode", denied.Message);
        });
    }

    // ── 流式阶段编排 ──

    [Fact]
    public void 流式阶段_准备后字节且设备端不产生中转()
    {
        void AssertStages(string prepareMessage, string expectedMessage)
        {
            var progress = new RecordingProgress();
            var calls = new List<string>();

            DeviceFilePane.RunStreamStagesAsync(progress, prepareMessage,
                prepare: () => { calls.Add("prepare"); return Task.CompletedTask; },
                bytes: () =>
                {
                    progress.Report((25.0, ""));
                    calls.Add("bytes");
                    return Task.CompletedTask;
                }).GetAwaiter().GetResult();

            Assert.Equal(["prepare", "bytes"], calls);
            Assert.Equal(2, progress.Events.Count);
            Assert.True(double.IsNaN(progress.Events[0].pct), "准备阶段应报不确定态");
            Assert.Equal(expectedMessage, progress.Events[0].msg);
            Assert.Equal(25.0, progress.Events[1].pct);
        }

        LangScope.InZh(() => AssertStages(
            Loc.T("正在准备传输：正在经流式通道读取…"), "正在准备传输：正在经流式通道读取…"));
        LangScope.InEn(() => AssertStages(
            Loc.T("正在准备传输：正在经流式通道读取…"), "Preparing transfer: reading over the streaming channel…"));
    }

    sealed class RecordingProgress : IProgress<(double pct, string msg)>
    {
        public List<(double pct, string msg)> Events { get; } = [];
        public void Report((double pct, string msg) value) => Events.Add(value);
    }
}
