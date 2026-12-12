using Avalonia.Controls;
using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog() : this("", "", "", false) { }

    public ConfirmDialog(string title, string body, string confirmText, bool danger)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        BodyText.Text = body;
        CancelButton.Content = Strings.Get("Cancel");
        ConfirmButton.Content = confirmText;
        if (danger)
        {
            ConfirmButton.Classes.Remove("primary");
            ConfirmButton.Classes.Add("danger");
        }
        CancelButton.Click += (_, _) => Close(false);
        ConfirmButton.Click += (_, _) => Close(true);
        // Lo destructivo no queda como botón por defecto: Enter cancela, para no borrar por accidente.
        CancelButton.IsDefault = danger;
        ConfirmButton.IsDefault = !danger;
        CancelButton.IsCancel = true;
    }
}
