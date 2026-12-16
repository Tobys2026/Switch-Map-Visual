namespace SwitchVisualMap.Models;

public enum EventSeverity { Info, Warning, Fault }

/// <summary>One line in the Events tab: a link change, a fault, or a connection change.</summary>
public sealed record EventEntry(System.DateTime Time, string Text, EventSeverity Severity)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public bool IsInfo => Severity == EventSeverity.Info;
    public bool IsWarning => Severity == EventSeverity.Warning;
    public bool IsFault => Severity == EventSeverity.Fault;
}
