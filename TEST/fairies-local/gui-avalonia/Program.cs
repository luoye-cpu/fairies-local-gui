using System;
using System.Linq;
using Avalonia;

namespace FairiesLocalGui.Avalonia;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // headless 分支绝不创建 Avalonia 窗口：必须在 BuildAvaloniaApp 之前分流。
        // 裸 -h/--help 也走 headless 的帮助输出，避免把帮助参数传给 GUI 后挂住不退出。
        if (args.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase))
            || args.Any(a => a is "-h" or "--help" or "/?")
            || args.Any(a => a is "--list-models" or "--check"))
        {
            return HeadlessRunner.RunAsync(args).GetAwaiter().GetResult();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    // Avalonia 配置，勿删；可视化设计器也会用。
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}