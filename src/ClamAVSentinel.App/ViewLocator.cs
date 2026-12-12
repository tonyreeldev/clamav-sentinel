using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ClamAVSentinel.App.ViewModels;

namespace ClamAVSentinel.App;

/// <summary>Busca la vista de cada página por convención: ViewModels.XxxViewModel → Views.Pages.XxxView.</summary>
public sealed class ViewLocator : IDataTemplate
{
    public Control Build(object? data)
    {
        var name = data!.GetType().FullName!.Replace(".ViewModels.", ".Views.Pages.").Replace("ViewModel", "View");
        var type = Type.GetType(name);
        return type is null ? new TextBlock { Text = $"Falta la vista {name}" } : (Control)Activator.CreateInstance(type)!;
    }

    public bool Match(object? data) => data is PageViewModel;
}
