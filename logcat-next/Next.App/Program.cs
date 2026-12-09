using Avalonia;
using Next.App.Services;
using Next.App.Storage;
using Next.Interop;

namespace Next.App;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // 持久化根与设置服务在 Avalonia 启动前装配一次（design D10），启动期失败即可留痕
        var resolved = StorageRootResolver.ResolveDefault();
        var roots = resolved.Roots;
        AppStorage.Initialize(roots, NextSettingsService.Create(roots), resolved.FallbackReason);
        StartupLog.Initialize(roots.LogPath);
        // 启动行记录解析出的根路径与会话内与否（design D4）：可写时用户报障可直接拿到产物位置；
        // 仅会话内降级时附加探测失败原因（日志本身不落盘，明示由界面承担）
        StartupLog.Write("INFO",
            $"start root={roots.Root ?? "<session-only>"} sessionOnly={roots.SessionOnly} cache={roots.CacheDir}"
            + (resolved.FallbackReason is { } f ? $" fallback={f.Failure}:{f.Detail}" : ""));

        // 启动维护后台调度、消息循环返回后收尾（design D4/D5）；失败均降级为日志
        var lifecycle = new AppLifecycle();
        AppLifecycle.Current = lifecycle;
        lifecycle.Start(LogcoreMaintenance.BuildRequest(roots.CacheDir, roots.TempDir));
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            lifecycle.Shutdown();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions());
}
