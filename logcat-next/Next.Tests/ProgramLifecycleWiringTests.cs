using Xunit;

namespace Next.Tests;

/// <summary>
/// 启动 / 退出接线守卫（tasks 4.1，design D7）：启动入口调度维护并以 finally 收尾。
/// 先断言源码扫描命中目标片段，避免扫描空转造成假阳性。
/// </summary>
public class ProgramLifecycleWiringTests
{
    [Fact]
    public void MainSchedulesMaintenanceAndShutsDownInFinally()
    {
        var path = Path.Combine(RepoRoot(), "logcat-next", "Next.App", "Program.cs");
        var source = File.ReadAllText(path);

        Assert.False(string.IsNullOrWhiteSpace(source), "源码扫描未命中 Program.cs");

        var start = source.IndexOf("lifecycle.Start(", StringComparison.Ordinal);
        Assert.True(start >= 0, "启动入口应调度一次后台维护");

        var finallyIndex = source.IndexOf("finally", StringComparison.Ordinal);
        var shutdown = source.IndexOf("lifecycle.Shutdown()", StringComparison.Ordinal);
        Assert.True(finallyIndex >= 0, "消息循环应用 try/finally 包裹");
        Assert.True(shutdown > finallyIndex, "收尾应在 finally 中调用");
        Assert.True(start < shutdown, "维护调度应先于收尾");
    }

    static string RepoRoot()
    {
        var attr = typeof(ProgramLifecycleWiringTests).Assembly.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
        return (string)attr!.ConstructorArguments[1].Value!;
    }
}
