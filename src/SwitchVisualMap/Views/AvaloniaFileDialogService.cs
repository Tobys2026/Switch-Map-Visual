using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using SwitchVisualMap.Services;

namespace SwitchVisualMap.Views;

public class AvaloniaFileDialogService : IFileDialogService
{
    private readonly TopLevel _owner;

    public AvaloniaFileDialogService(TopLevel owner) => _owner = owner;

    public async Task<string?> PickSaveFileAsync(string title, string suggestedFileName)
    {
        var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "txt",
            ShowOverwritePrompt = true,
            FileTypeChoices = new List<FilePickerFileType>
            {
                new("Text Files") { Patterns = new[] { "*.txt" } },
                new("JSON Files") { Patterns = new[] { "*.json" } },
                new("All Files") { Patterns = new[] { "*" } }
            }
        });

        return file?.TryGetLocalPath();
    }
}
