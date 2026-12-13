using System.Diagnostics;
using Next.App.Localization;
using Next.App.Services;
using Next.App.Storage;
using Next.App.ViewModels;
using Next.Interop;
using Xunit;

namespace Next.Tests;

/// <summary>
/// next 端到端（tasks 3.7）：以引擎测试代理程序跑真链路。
/// 前置：cargo build -p logcore 与 cargo build --bin logcore-test-proxy。
/// </summary>
public class FileProxyIntegrationTests
{
    static string RepoRoot
    {
        get
        {
            var attr = typeof(FileProxyIntegrationTests).Assembly
                .GetCustomAttributesData()
                .FirstOrDefault(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                    && (string)a.ConstructorArguments[0].Value! == "RepoRoot");
            return (string)attr!.ConstructorArguments[1].Value!;
        }
    }

    /// <summary>
    /// 测试代理 exe：跟随 dll 所在目录。预检脚本把 LOGCORE_DLL 指向本次运行的原生库快照，
    /// 快照目录同时含 dll 与代理 exe；未置位时回落开发树 cargo 产物。
    /// </summary>
    static string ProxyExe
    {
        get
        {
            var fromEnv = Environment.GetEnvironmentVariable("LOGCORE_DLL");
            var dir = string.IsNullOrEmpty(fromEnv)
                ? Path.Combine(RepoRoot, "logcore", "target", "debug")
                : Path.GetDirectoryName(fromEnv)!;
            return Path.Combine(dir, "logcore-test-proxy.exe");
        }
    }

    static async Task<ProxyHandle> StartProxyAsync(string pipe, string serveDir)
    {
        Assert.True(File.Exists(ProxyExe), $"缺少测试代理：{ProxyExe}（先 cargo build --bin logcore-test-proxy）");
        var psi = new ProcessStartInfo(ProxyExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipe);
        psi.ArgumentList.Add("--serve");
        psi.ArgumentList.Add(serveDir);
        var process = Process.Start(psi)!;
        await Task.Delay(400);
        if (process.HasExited)
        {
            throw new InvalidOperationException(
                $"测试代理启动失败：{await process.StandardError.ReadToEndAsync()}");
        }
        return new ProxyHandle(process);
    }

    /// <summary>
    /// 测试代理句柄：代理监听端设计上永不自行退出，用例结束必须显式收尾（杀整棵进程树）。
    /// 不能只依赖 testhost 的 job 清理——清理不生效时孤儿代理会锁住 exe，并拖住调用方命令直到超时。
    /// </summary>
    sealed class ProxyHandle(Process process) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5_000);
                }
            }
            catch (InvalidOperationException)
            {
                // 已退出或句柄已失效：无需处理
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    static string WriteSample(string dir, string name, int rows)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < rows; i++)
        {
            sb.Append($"11-24 10:00:{(i / 60 % 60):D2}.{(i * 7 % 1000):D3}")
              .Append("  1  1 ")
              .Append("ProxyTag : message ")
              .AppendLine(i.ToString());
        }
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    static string NewTempRoot() =>
        Path.Combine(Path.GetTempPath(), $"next-proxy-it-{Guid.NewGuid():N}");

    static StorageRoots Roots(string root)
    {
        Directory.CreateDirectory(root);
        var temp = Path.Combine(root, "temp");
        Directory.CreateDirectory(temp);
        return new StorageRoots(root, temp);
    }

    static async Task<LogLoadOutcome> LoadAsync(
        string path, StorageRoots roots, FileProxySettings settings)
        => await LogFileLoader.LoadAsync(
            path, roots, onLoaded: null, CancellationToken.None,
            encoding: OpenEncoding.Auto, entry: null, fileProxy: settings);

    [Fact]
    public async Task OnModeLoadsThroughExternalProxy()
    {
        var serveDir = NewTempRoot();
        var root = NewTempRoot();
        var pipe = $"next-it-{Guid.NewGuid():N}";
        var sample = WriteSample(serveDir, "real.log", 40);
        using var proxy = await StartProxyAsync(pipe, serveDir);
        var outcome = await LoadAsync(sample, Roots(root), new FileProxySettings
        {
            Mode = "on",
            PipeName = pipe,
            LaunchFile = "",
            LaunchTimeoutMs = 3000,
        });
        try
        {
            Assert.Equal("FileProxy", outcome.Descriptor.Channel);
            Assert.Equal(40ul, outcome.Rows);
        }
        finally
        {
            outcome.Source.Dispose();
            Cleanup(root, serveDir);
        }
    }

    [Fact]
    public async Task AutoModeReadsReadableTextDirectly()
    {
        var serveDir = NewTempRoot();
        var root = NewTempRoot();
        var pipe = $"next-it-{Guid.NewGuid():N}";
        var sample = WriteSample(serveDir, "direct.log", 30);
        using var proxy = await StartProxyAsync(pipe, serveDir);
        var outcome = await LoadAsync(sample, Roots(root), new FileProxySettings
        {
            Mode = "auto",
            PipeName = pipe,
            LaunchFile = "",
            LaunchTimeoutMs = 3000,
        });
        try
        {
            Assert.Equal("Local", outcome.Descriptor.Channel);
            Assert.Equal(30ul, outcome.Rows);
        }
        finally
        {
            outcome.Source.Dispose();
            Cleanup(root, serveDir);
        }
    }

    [Fact]
    public async Task AutoModeFallsBackToProxyWhenDirectOpenFails()
    {
        var serveDir = NewTempRoot();
        var root = NewTempRoot();
        var pipe = $"next-it-{Guid.NewGuid():N}";
        WriteSample(serveDir, "fallback.log", 25);
        // 请求路径是同名目录：metadata 成功但 File::open 失败 → 自动模式转代理；
        // 代理直开同名目录也失败，按 basename 回退到 serveDir（模拟「直开失败但代理可读」）。
        var requestPath = Path.Combine(NewTempRoot(), "fallback.log");
        Directory.CreateDirectory(requestPath);
        using var proxy = await StartProxyAsync(pipe, serveDir);
        var outcome = await LoadAsync(requestPath, Roots(root), new FileProxySettings
        {
            Mode = "auto",
            PipeName = pipe,
            LaunchFile = "",
            LaunchTimeoutMs = 3000,
        });
        try
        {
            Assert.Equal("FileProxy", outcome.Descriptor.Channel);
            Assert.Equal(25ul, outcome.Rows);
        }
        finally
        {
            outcome.Source.Dispose();
            Cleanup(root, serveDir);
        }
    }

    [Fact]
    public async Task ManualProxyNotRunningReportsGuidance()
    {
        var root = NewTempRoot();
        var sample = WriteSample(root, "manual.log", 5);
        var exc = await Assert.ThrowsAsync<LogcoreException>(async () =>
            await LoadAsync(sample, Roots(root), new FileProxySettings
            {
                Mode = "on",
                PipeName = $"next-it-{Guid.NewGuid():N}",
                LaunchFile = "",
                LaunchTimeoutMs = 3000,
            }));
        try
        {
            Assert.Equal(LogcoreErrorCodes.ProxyNotConnected, exc.Code);
            Assert.Equal("Error.Load.ProxyNotConnected",
                MainViewModel.LoadFailureStatusKey(exc.Code));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task CancelledBeforeCommitLeavesNoSpoolDirectory()
    {
        var serveDir = NewTempRoot();
        var root = NewTempRoot();
        var pipe = $"next-it-{Guid.NewGuid():N}";
        var sample = WriteSample(serveDir, "cancel.log", 10);
        using var proxy = await StartProxyAsync(pipe, serveDir);
        var roots = Roots(root);
        var source = LogFileLoader.Plan(sample, roots, OpenEncoding.Auto, new FileProxySettings
        {
            Mode = "on",
            PipeName = pipe,
            LaunchFile = "",
            LaunchTimeoutMs = 3000,
        });
        try
        {
            var vm = new MainViewModel(MakeLocalization());
            vm.ConfirmHugeFile = _ => Task.FromResult(false);
            Assert.False(await vm.ShouldProceedWithHugeFileAsync(
                "ProxySpool", FileProxyConfig.HugeFileThreshold));
            source.Dispose();
            Assert.Empty(Directory.GetDirectories(roots.TempDir));
        }
        finally
        {
            source.Dispose();
            Cleanup(root, serveDir);
        }
    }

    static LocalizationService MakeLocalization()
    {
        var dir = Path.GetDirectoryName(typeof(LocalizationService).Assembly.Location)!;
        return new LocalizationService(
            LocalizationService.LoadStrings(dir, "Strings.zh-CN.json"),
            LocalizationService.LoadStrings(dir, "Strings.en.json"),
            new FixedSettings(),
            () => "zh-CN");
    }

    static void Cleanup(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    sealed class FixedSettings : ISettingsService
    {
        public string? Lang { get; private set; }
        public void SetLanguage(string langCode) => Lang = langCode;
    }
}
