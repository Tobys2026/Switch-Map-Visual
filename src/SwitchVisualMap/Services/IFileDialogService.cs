using System.Threading.Tasks;

namespace SwitchVisualMap.Services;

/// <summary>Lets view models ask for a save location without referencing the UI toolkit.</summary>
public interface IFileDialogService
{
    /// <summary>Returns the chosen path, or null if the user cancelled.</summary>
    Task<string?> PickSaveFileAsync(string title, string suggestedFileName);
}
