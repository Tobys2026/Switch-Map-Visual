using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;

namespace SwitchVisualMap.Views;

/// <summary>Fits the window to the space it has: screen size on open, breakpoints on resize, and UI zoom.</summary>
public partial class MainWindow
{
    // Widths are in layout units, i.e. after display scaling and zoom
    private const double SideDetailsFull = 1060;   // every column plus a full-width details panel
    private const double SideDetails = 900;        // narrower details panel, fewer columns
    private const double Compact = 760;            // hostname above the front panel, shorter status bar
    private const double Tiny = 640;

    private static readonly double[] ZoomSteps = { 0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6 };
    private double _zoom = 1.0;

    private static string ZoomFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SwitchVisualMap", "zoom.txt");

    private void InitializeLayout()
    {
        SizeChanged += (_, _) => ApplyLayout();
        Opened += (_, _) => { FitToScreen(); ApplyLayout(); };

        try
        {
            if (File.Exists(ZoomFile) && double.TryParse(File.ReadAllText(ZoomFile), CultureInfo.InvariantCulture, out double saved))
                SetZoom(saved, save: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Never open larger than the screen's usable area.</summary>
    private void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null) return;

        double maxWidth = screen.WorkingArea.Width / screen.Scaling - 24;
        double maxHeight = screen.WorkingArea.Height / screen.Scaling - 48;
        if (Width > maxWidth) Width = Math.Max(MinWidth, maxWidth);
        if (Height > maxHeight) Height = Math.Max(MinHeight, maxHeight);
    }

    private void ApplyLayout()
    {
        double width = ClientSize.Width / _zoom;
        double height = ClientSize.Height / _zoom;
        if (width <= 0 || height <= 0) return;

        ApplyWidth(width);
        ApplyFaceplate(width, height);

        // Under the table the details take a share of the height; beside it they use all of it
        this.FindControl<ScrollViewer>("PortDetails")!.MaxHeight =
            width < SideDetails ? Math.Clamp(height * 0.31, 160, 290) : double.PositiveInfinity;
    }

    private void ApplyWidth(double width)
    {
        bool detailsBelow = width < SideDetails;
        double detailsWidth = width >= SideDetailsFull ? 292 : 240;

        Classes.Set("medium", width < SideDetailsFull && !detailsBelow);
        Classes.Set("compact", width < Compact);
        Classes.Set("tiny", width < Tiny);

        var body = this.FindControl<Grid>("BodyGrid")!;
        body.ColumnDefinitions[0].Width = new GridLength(width < Compact ? 92 : 118);

        var page = this.FindControl<Grid>("PortsPage")!;
        var list = this.FindControl<Border>("PortListPane")!;
        var details = this.FindControl<ScrollViewer>("PortDetails")!;

        page.ColumnDefinitions[1].Width = new GridLength(detailsBelow ? 0 : detailsWidth);
        Grid.SetRow(details, detailsBelow ? 1 : 0);
        Grid.SetColumn(details, detailsBelow ? 0 : 1);
        list.BorderThickness = detailsBelow ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);

        this.FindControl<Border>("MacHeader")!.BorderThickness = new Thickness(0, detailsBelow ? 0 : 1, 0, 0);

        // Below the table the three detail blocks sit side by side; beside it they stack
        double block = detailsBelow ? 260 : detailsWidth - 24;
        foreach (var name in new[] { "DetailInfo", "DetailMacs", "DetailActions" })
            this.FindControl<Control>(name)!.Width = block;
    }

    /// <summary>The front panel is scaled as one piece so it always fits, and grows a little on big screens.</summary>
    private void ApplyFaceplate(double width, double height)
    {
        var header = this.FindControl<DockPanel>("FaceplateHeader")!;
        var identity = this.FindControl<StackPanel>("SwitchIdentity")!;
        var box = this.FindControl<Viewbox>("FaceplateBox")!;

        bool above = width < Compact;
        DockPanel.SetDock(identity, above ? Dock.Top : Dock.Left);
        identity.Orientation = above ? Avalonia.Layout.Orientation.Horizontal : Avalonia.Layout.Orientation.Vertical;
        identity.Width = above ? double.NaN : 158;
        identity.Margin = above ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 12, 0);

        int units = Math.Max(1, _viewModel?.Faceplate.Count ?? 1);
        box.MaxHeight = units == 1 ? Math.Max(100, height * 0.17) : Math.Max(150, height * 0.34);
    }

    // ------------------------------------------------------------------ zoom

    private void StepZoom(int direction)
    {
        int index = 0;
        for (int i = 1; i < ZoomSteps.Length; i++)
            if (Math.Abs(ZoomSteps[i] - _zoom) < Math.Abs(ZoomSteps[index] - _zoom)) index = i;

        SetZoom(ZoomSteps[Math.Clamp(index + direction, 0, ZoomSteps.Length - 1)], save: true);
    }

    private void SetZoom(double zoom, bool save)
    {
        _zoom = Math.Clamp(zoom, ZoomSteps[0], ZoomSteps[^1]);
        this.FindControl<LayoutTransformControl>("ZoomHost")!.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        ApplyLayout();

        if (!save) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ZoomFile)!);
            File.WriteAllText(ZoomFile, _zoom.ToString(CultureInfo.InvariantCulture));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => StepZoom(1);
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => StepZoom(-1);
    private void ZoomReset_Click(object? sender, RoutedEventArgs e) => SetZoom(1.0, save: true);
}
