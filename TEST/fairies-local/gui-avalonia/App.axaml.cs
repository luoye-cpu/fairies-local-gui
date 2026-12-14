using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace FairiesLocalGui.Avalonia;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 创建窗口前先按已保存的偏好应用主题；读取失败时保持系统默认，不阻塞启动。
            try
            {
                var savedTheme = SettingsStore.Load().Theme;
                RequestedThemeVariant =
                    string.Equals(savedTheme, "Light", StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Light :
                    string.Equals(savedTheme, "Dark", StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Dark :
                    ThemeVariant.Default;
            }
            catch
            {
                RequestedThemeVariant = ThemeVariant.Default;
            }

            var smoke = desktop.Args?.Any(a => string.Equals(a, "--smoke", StringComparison.OrdinalIgnoreCase)) == true;

            var window = new MainWindow();
            desktop.MainWindow = window;

            if (smoke)
            {
                // 冒烟模式：创建窗口后约 1.5 秒自动关闭，避免无头验证时阻塞。
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    window.Close();
                };
                timer.Start();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}