using System;

namespace SwitchVisualMap.ViewModels;

/// <summary>
/// Thin seam between view models and the UI toolkit's dispatcher. The app installs the
/// Avalonia implementation at startup; by default (unit tests) everything runs inline.
/// </summary>
public static class UiDispatcher
{
    public static Func<bool> CheckAccess { get; set; } = () => true;
    public static Action<Action> Post { get; set; } = a => a();
    public static Action<Action> Invoke { get; set; } = a => a();
}
