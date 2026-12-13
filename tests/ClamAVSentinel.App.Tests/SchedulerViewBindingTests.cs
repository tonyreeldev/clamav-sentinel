using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.App.Views.Pages;

namespace ClamAVSentinel.App.Tests;

public class SchedulerViewBindingTests
{
    [Fact]
    public Task CambiarLaHora_EnLaPantalla_LlegaAlFormularioYSeGuarda() => HeadlessApp.Session.Dispatch(() =>
    {
        using var settings = new TempSettings();
        var vm = new SchedulerViewModel(settings.Store, new ScriptedDialogs(), _ => Task.FromResult<string?>(null), post: a => a());
        vm.NewCommand.Execute(null);
        var window = new Window { Content = new SchedulerView { DataContext = vm }, Width = 1000, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var combos = window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible).ToList();
        Assert.Equal(2, combos.Count); // hora y minutos (diario: sin día)
        combos[0].SelectedIndex = 22;
        combos[1].SelectedIndex = 9;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new TimeSpan(22, 45, 0), vm.Editor!.Time);

        vm.SaveCommand.Execute(null);
        Assert.Equal(new TimeOnly(22, 45), settings.Store.Current.Schedules.Single().Time);

        // Editar: cambiar la hora del existente.
        vm.Rows.Single().EditCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        combos = window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible).ToList();
        Assert.Equal(22, combos[0].SelectedIndex);
        Assert.Equal(9, combos[1].SelectedIndex);
        combos[0].SelectedIndex = 7;
        combos[1].SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        vm.SaveCommand.Execute(null);
        Assert.Equal(new TimeOnly(7, 5), settings.Store.Current.Schedules.Single().Time);
        window.Close();
    }, CancellationToken.None);
}
