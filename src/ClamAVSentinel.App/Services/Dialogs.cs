using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ClamAVSentinel.App.Views;

namespace ClamAVSentinel.App.Services;

/// <summary>Diálogos reales sobre la ventana principal.</summary>
public sealed class Dialogs(Func<Window?> owner) : IDialogs
{
    public async Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger)
    {
        if (owner() is not { } window)
            return false;
        return await new ConfirmDialog(title, body, confirmText, danger).ShowDialog<bool>(window);
    }

    public async Task<string?> SaveFileAsync(string suggestedName, string filterName, string extension)
    {
        if (owner() is not { } window)
            return null;
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(filterName) { Patterns = [$"*.{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<IReadOnlyList<string>> PickFoldersAsync()
    {
        if (owner() is not { } window)
            return [];
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = true });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        if (owner() is not { } window)
            return [];
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }
}
