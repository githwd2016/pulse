using Avalonia;

namespace Pulse.App;

internal static class Program
{
    // 在 AppMain 之前不要使用 Avalonia 或依赖同步上下文的代码。
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
