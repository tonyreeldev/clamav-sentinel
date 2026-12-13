using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Quarantine;

namespace ClamAVSentinel.App.Tests;

public sealed class QuarantineExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cs-export-" + Guid.NewGuid().ToString("N"));

    public QuarantineExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class SaveTo(string path) : IDialogs
    {
        public Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger) => Task.FromResult(true);
        public Task<string?> SaveFileAsync(string suggestedName, string filterName, string extension) => Task.FromResult<string?>(path);
        public Task<IReadOnlyList<string>> PickFoldersAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> PickFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
    }

    [Fact]
    public async Task ArchivoBloqueado_AvisaSinLanzar()
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"));
        var service = new QuarantineService(new QuarantineStore(Path.Combine(_dir, "q")), history);
        var bad = Path.Combine(_dir, "malo.exe");
        File.WriteAllText(bad, "x");
        await service.QuarantineManyAsync([(bad, "Win.Test")], null);
        var target = Path.Combine(_dir, "informe.csv");
        var vm = new QuarantineViewModel(service, history, new SaveTo(target));

        using (new FileStream(target, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) // como Excel
        {
            await vm.ExportCommand.ExecuteAsync(null);
        }

        Assert.Equal("error", vm.ResultKind);
        Assert.NotNull(vm.ResultText);

        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal("success", vm.ResultKind);
        Assert.Contains("Win.Test", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://x\",\"y\").exe", "\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\").exe\"")]
    [InlineData("+cmd", "\"'+cmd\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData(@"C:\Users\a.exe", "\"C:\\Users\\a.exe\"")]
    public void Csv_NeutralizaFormulas(string value, string expected) =>
        Assert.Equal(expected, QuarantineViewModel.Csv(value));
}
