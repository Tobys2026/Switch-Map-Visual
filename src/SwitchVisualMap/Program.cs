using System;
using Avalonia;

namespace SwitchVisualMap;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Services.DisplayScaling.Apply();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
