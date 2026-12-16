using System.Collections.Generic;

namespace SwitchVisualMap.Models;

/// <summary>One vertical pair of jacks on the front panel (odd on top, even below).</summary>
public sealed record FaceplateColumn(IReadOnlyList<PortInfo> Ports);

/// <summary>A block of columns separated from its neighbours by a small gap, as on the hardware.</summary>
public sealed record FaceplateGroup(IReadOnlyList<FaceplateColumn> Columns);

/// <summary>One physical switch (stack member): copper blocks on the left, uplink cages on the right.</summary>
public sealed record FaceplateUnit(string Label, IReadOnlyList<FaceplateGroup> Groups, IReadOnlyList<FaceplateColumn> Uplinks)
{
    public bool HasLabel => Label.Length > 0;
}

/// <summary>A show command that can be included in an export.</summary>
public sealed class ExportItem : SwitchVisualMap.ViewModels.ViewModelBase
{
    private bool _isSelected = true;

    public ExportItem(string title, string command)
    {
        Title = title;
        Command = command;
    }

    public string Title { get; }
    public string Command { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
