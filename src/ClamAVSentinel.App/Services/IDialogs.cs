namespace ClamAVSentinel.App.Services;

/// <summary>Diálogos que los ViewModels piden sin conocer las ventanas (y que las pruebas pueden simular).</summary>
public interface IDialogs
{
    Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger);

    /// <summary>Ruta elegida para guardar, o null si el usuario canceló.</summary>
    Task<string?> SaveFileAsync(string suggestedName, string filterName, string extension);

    /// <summary>Carpetas o archivos elegidos para analizar (vacío si canceló).</summary>
    Task<IReadOnlyList<string>> PickFoldersAsync();
    Task<IReadOnlyList<string>> PickFilesAsync();
}
