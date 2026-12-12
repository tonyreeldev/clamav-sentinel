using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using ClamAVSentinel.App.ViewModels;

namespace ClamAVSentinel.App.Views.Pages;

public partial class ScanView : UserControl
{
    public ScanView()
    {
        InitializeComponent();
        DropZone.AddHandler(DragDrop.DragEnterEvent, (_, _) => DropZone.Classes.Add("over"));
        DropZone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropZone.Classes.Remove("over"));
        DropZone.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropZone.Classes.Remove("over");
        if (DataContext is not ScanViewModel vm || e.DataTransfer.TryGetFiles() is not { } items)
            return;
        vm.AddTargets(items.Select(i => i.TryGetLocalPath()).OfType<string>());
    }
}
