using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using ClamAVSentinel.Core.Updates;

namespace ClamAVSentinel.App.Services;

/// <summary>
/// Busca versiones nuevas de la app en las publicaciones de GitHub y, en Windows, descarga el instalador, comprueba su
/// SHA-256 (archivo ".sha256" de la misma publicación) y lo ejecuta en modo silencioso. Sin suma no instala nada.
/// </summary>
public sealed class AppUpdateService(HttpMessageHandler? handler = null)
{
    /// <summary>Sufijo del instalador de esta plataforma; null donde aún no hay instalación automática.</summary>
    public static string? InstallerSuffix => OperatingSystem.IsWindows() ? "-setup-x64.exe" : null;

    private readonly HttpClient _http = CreateClient(handler);

    private static HttpClient CreateClient(HttpMessageHandler? handler)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(30);
        // GitHub exige User-Agent; solo el nombre y la versión de la app.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClamAVSentinel/" + AppLinks.Version);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>La publicación más reciente si es posterior a la versión instalada; null si no hay o no se pudo consultar.</summary>
    public async Task<AppRelease?> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(AppRelease.LatestApiUrl, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null; // aún sin publicaciones
        response.EnsureSuccessStatusCode();
        var release = AppRelease.Parse(await response.Content.ReadAsStringAsync(ct), InstallerSuffix);
        return release is not null && AppRelease.IsNewer(release.Version, currentVersion) ? release : null;
    }

    /// <summary>Descarga el instalador y su suma; devuelve la ruta solo si la suma coincide.</summary>
    public async Task<string> DownloadAsync(AppRelease release, CancellationToken ct = default)
    {
        if (release.InstallerUrl is null || release.ChecksumUrl is null || release.InstallerName is null)
            throw new InvalidOperationException("La publicación no trae instalador con suma SHA-256.");
        var expected = AppRelease.ParseChecksum(await _http.GetStringAsync(release.ChecksumUrl, ct))
            ?? throw new InvalidDataException("El archivo .sha256 no es válido.");
        var dir = Path.Combine(Path.GetTempPath(), "ClamAVSentinel-update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Path.GetFileName(release.InstallerName));
        using (var download = new HttpClient { Timeout = TimeSpan.FromMinutes(15) })
        {
            download.DefaultRequestHeaders.UserAgent.ParseAdd("ClamAVSentinel/" + AppLinks.Version);
            await using var source = await download.GetStreamAsync(release.InstallerUrl, ct);
            await using var file = File.Create(path);
            await source.CopyToAsync(file, ct);
        }
        string actual;
        await using (var file = File.OpenRead(path))
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        if (actual != expected)
        {
            File.Delete(path);
            throw new InvalidDataException("La suma SHA-256 del instalador no coincide; no se instala.");
        }
        return path;
    }

    /// <summary>Ejecuta el instalador en silencio; el instalador vuelve a abrir la app al terminar.</summary>
    public static void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL") { UseShellExecute = true });
}
