using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace SwitchVisualMap.Services;

/// <summary>
/// Avalonia runs as an X11 (XWayland) client. With Hyprland's "xwayland:force_zero_scaling" the compositor does not
/// scale such windows and publishes no DPI either, so the whole UI comes out small. This passes each monitor's scale
/// to Avalonia before it starts. Other desktops publish Xft.dpi, which Avalonia already honours.
/// </summary>
public static class DisplayScaling
{
    private const string ScreenFactorsVariable = "AVALONIA_SCREEN_SCALE_FACTORS";

    public static void Apply()
    {
        if (!OperatingSystem.IsLinux()) return;
        if (Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE") == null) return;

        // Anything the user has set themselves wins
        if (Environment.GetEnvironmentVariable(ScreenFactorsVariable) != null) return;
        if (Environment.GetEnvironmentVariable("AVALONIA_GLOBAL_SCALE_FACTOR") != null) return;

        try
        {
            if (!IsZeroScalingForced(Hyprctl("getoption xwayland:force_zero_scaling -j"))) return;

            string? factors = ScreenFactors(Hyprctl("monitors -j"));
            if (factors != null)
                Environment.SetEnvironmentVariable(ScreenFactorsVariable, factors);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not read the display scale: {ex.Message}");
        }
    }

    public static bool IsZeroScalingForced(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("bool", out var flag)) return flag.GetBoolean();
        return root.TryGetProperty("int", out var number) && number.GetInt32() != 0;
    }

    /// <summary>"eDP-1=1.25;HDMI-A-1=1" from "hyprctl monitors -j", or null when nothing is scaled.</summary>
    public static string? ScreenFactors(string monitorsJson)
    {
        using var document = JsonDocument.Parse(monitorsJson);
        var monitors = new List<(string Name, double Scale)>();

        foreach (var monitor in document.RootElement.EnumerateArray())
        {
            string? name = monitor.GetProperty("name").GetString();
            double scale = monitor.GetProperty("scale").GetDouble();
            if (!string.IsNullOrEmpty(name) && scale > 0)
                monitors.Add((name, scale));
        }

        if (monitors.All(m => Math.Abs(m.Scale - 1) < 0.01)) return null;
        return string.Join(";", monitors.Select(m => $"{m.Name}={m.Scale.ToString(CultureInfo.InvariantCulture)}"));
    }

    private static string Hyprctl(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("hyprctl", arguments)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;

        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(1000))
        {
            process.Kill();
            throw new TimeoutException("hyprctl did not answer");
        }
        return output.Result;
    }
}
