#nullable enable

using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace UGotchaT.Nucleo;

public sealed partial class ActualizadorService : IDisposable
{
    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    private const string UrlReleaseYtDlp = "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";
    private const string UrlFfmpegWindows = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private const string UrlFfmpegLinux = "https://johnvansickle.com/ffmpeg/releases/ffmpeg-release-amd64-static.tar.xz";

    public ActualizadorService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TuApp/1.0 (+https://tudominio.example)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task ActualizarTodoAsync(BinariosManager.RutasBinarios rutas, BinariosManager.Plataforma plataforma, IProgress<(double progreso, string mensaje)> progreso, CancellationToken ct = default)
    {
        progreso.Report((0.0, "Consultando última versión de yt-dlp..."));
        await ActualizarYtDlpAsync(rutas.YtDlp, plataforma, progreso, ct);

        progreso.Report((0.5, "Descargando ffmpeg/ffprobe..."));
        await ActualizarFfmpegAsync(rutas, plataforma, progreso, ct);

        progreso.Report((1.0, "Actualización completada."));
    }

    private async Task ActualizarYtDlpAsync(string destinoYtDlp, BinariosManager.Plataforma plataforma, IProgress<(double, string)> progreso, CancellationToken ct)
    {
        ReleaseGitHub release = await ObtenerReleaseYtDlpAsync(ct);

        string nombreEsperado = plataforma == BinariosManager.Plataforma.Windows ? "yt-dlp.exe" : "yt-dlp_linux";
        var asset = Array.Find(release.Assets, a => a.Name == nombreEsperado) ?? throw new InvalidOperationException($"No se encontró el asset '{nombreEsperado}' en la release.");

        var assetSumas = Array.Find(release.Assets, a => a.Name is "SHA2-256SUMS" or "SHA2-256SUMS.txt");

        string temporal = await DescargarArchivoConProgresoAsync(asset.DownloadUrl, destinoYtDlp, progreso, 0.0, 0.45, ct);

        if (assetSumas is not null)
        {
            progreso.Report((0.47, "Verificando integridad de yt-dlp..."));
            bool valido = await VerificarChecksumAsync(temporal, assetSumas.DownloadUrl, nombreEsperado, ct);
            if (!valido)
            {
                File.Delete(temporal);
                throw new InvalidOperationException($"La suma de verificación de '{nombreEsperado}' no coincide. Descarga descartada por seguridad.");
            }
        }

        File.Move(temporal, destinoYtDlp, overwrite: true);

        if (plataforma == BinariosManager.Plataforma.Linux)
            OtorgarPermisoEjecucionEstatico(destinoYtDlp);
    }

    private async Task<ReleaseGitHub> ObtenerReleaseYtDlpAsync(CancellationToken ct)
    {
        using var respuesta = await _http.GetAsync(UrlReleaseYtDlp, ct);

        if (!respuesta.IsSuccessStatusCode)
        {
            if (respuesta.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            {
                bool esRateLimit = respuesta.Headers.TryGetValues("X-RateLimit-Remaining", out var valores) && valores.FirstOrDefault() == "0";

                string reinicio = "";
                if (esRateLimit && respuesta.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out long epoch))
                {
                    var hora = DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime();
                    reinicio = $" Podrás reintentar a partir de las {hora:HH:mm}.";
                }

                throw new InvalidOperationException(esRateLimit ? $"Límite de peticiones a GitHub alcanzado, prueba en unos minutos.{reinicio}" : $"GitHub rechazó la petición (403). Prueba de nuevo más tarde.");
            }

            throw new InvalidOperationException($"No se pudo consultar la última versión de yt-dlp (HTTP {(int)respuesta.StatusCode}).");
        }

        return await respuesta.Content.ReadFromJsonAsync<ReleaseGitHub>(cancellationToken: ct) ?? throw new InvalidOperationException("Respuesta de GitHub vacía o con formato inesperado.");
    }

    private async Task<bool> VerificarChecksumAsync(string archivoDescargado, string urlSumas, string nombreArchivo, CancellationToken ct)
    {
        string contenido = await _http.GetStringAsync(urlSumas, ct);

        string? lineaEsperada = contenido.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(l => l.EndsWith(nombreArchivo, StringComparison.Ordinal));

        if (lineaEsperada is null)
            return true;

        string hashEsperado = lineaEsperada.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        await using var stream = File.OpenRead(archivoDescargado);
        byte[] hashCalculado = await SHA256.HashDataAsync(stream, ct);
        string hashCalculadoHex = Convert.ToHexStringLower(hashCalculado);

        return string.Equals(hashEsperado, hashCalculadoHex, StringComparison.OrdinalIgnoreCase);
    }

    private async Task ActualizarFfmpegAsync(BinariosManager.RutasBinarios rutas, BinariosManager.Plataforma plataforma, IProgress<(double, string)> progreso, CancellationToken ct)
    {
        string urlPaquete = plataforma == BinariosManager.Plataforma.Windows ? UrlFfmpegWindows : UrlFfmpegLinux;
        string archivoTemporal = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(urlPaquete)}");

        await DescargarArchivoDirectoAsync(urlPaquete, archivoTemporal, progreso, 0.5, 0.9, ct);

        progreso.Report((0.92, "Extrayendo ffmpeg/ffprobe..."));
        string dirExtraccion = Path.Combine(Path.GetTempPath(), "ffmpeg_extract_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dirExtraccion);

        try
        {
            if (plataforma == BinariosManager.Plataforma.Windows)
                ExtraerZip(archivoTemporal, dirExtraccion);
            else
                ExtraerTarXz(archivoTemporal, dirExtraccion);

            string nombreFfmpeg = plataforma == BinariosManager.Plataforma.Windows ? "ffmpeg.exe" : "ffmpeg";
            string nombreFfprobe = plataforma == BinariosManager.Plataforma.Windows ? "ffprobe.exe" : "ffprobe";

            string rutaFfmpegExtraida = BuscarArchivoRecursivo(dirExtraccion, nombreFfmpeg) ?? throw new FileNotFoundException($"No se encontró {nombreFfmpeg} en el paquete descargado.");
            string rutaFfprobeExtraida = BuscarArchivoRecursivo(dirExtraccion, nombreFfprobe) ?? throw new FileNotFoundException($"No se encontró {nombreFfprobe} en el paquete descargado.");

            string ffmpegTmp = rutas.Ffmpeg + ".tmp";
            string ffprobeTmp = rutas.Ffprobe + ".tmp";

            File.Copy(rutaFfmpegExtraida, ffmpegTmp, overwrite: true);
            File.Copy(rutaFfprobeExtraida, ffprobeTmp, overwrite: true);

            File.Move(ffmpegTmp, rutas.Ffmpeg, overwrite: true);
            File.Move(ffprobeTmp, rutas.Ffprobe, overwrite: true);

            if (plataforma == BinariosManager.Plataforma.Linux)
            {
                OtorgarPermisoEjecucionEstatico(rutas.Ffmpeg);
                OtorgarPermisoEjecucionEstatico(rutas.Ffprobe);
            }
        }
		
        finally
        {
            try { File.Delete(archivoTemporal); } catch { /* best-effort */ }
            try { Directory.Delete(dirExtraccion, recursive: true); } catch { /* best-effort */ }
        }
    }

    private async Task<string> DescargarArchivoConProgresoAsync(string url, string destino, IProgress<(double, string)> progreso, double rangoInicio, double rangoFin, CancellationToken ct)
    {
        string temporal = destino + ".tmp";

        try
        {
            using var respuesta = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            respuesta.EnsureSuccessStatusCode();

            long? total = respuesta.Content.Headers.ContentLength;
            await using (var streamOrigen = await respuesta.Content.ReadAsStreamAsync(ct))
            await using (var streamDestino = File.Create(temporal))
            {
                byte[] buffer = new byte[81920];
                long leidoTotal = 0;
                int leidos;
                while ((leidos = await streamOrigen.ReadAsync(buffer, ct)) > 0)
                {
                    await streamDestino.WriteAsync(buffer.AsMemory(0, leidos), ct);
                    leidoTotal += leidos;

                    if (total is > 0)
                    {
                        double fraccion = (double)leidoTotal / total.Value;
                        double global = rangoInicio + (fraccion * (rangoFin - rangoInicio));
                        progreso.Report((global, $"Descargando {Path.GetFileName(destino)}... {fraccion:P0}"));
                    }
                }
            }

            return temporal;
        }
        catch
        {
            try { if (File.Exists(temporal)) File.Delete(temporal); } catch { /* best-effort */ }
            throw;
        }
    }

    private async Task DescargarArchivoDirectoAsync(string url, string destino, IProgress<(double, string)> progreso, double rangoInicio, double rangoFin, CancellationToken ct)
    {
        string temporal = await DescargarArchivoConProgresoAsync(url, destino, progreso, rangoInicio, rangoFin, ct);
        File.Move(temporal, destino, overwrite: true);
    }

    private static void ExtraerZip(string zipPath, string destino) => ZipFile.ExtractToDirectory(zipPath, destino, overwriteFiles: true);

    private static void ExtraerTarXz(string tarXzPath, string destino)
    {
        using var proceso = new System.Diagnostics.Process();
        proceso.StartInfo.FileName = "tar";
        proceso.StartInfo.ArgumentList.Add("-xJf");
        proceso.StartInfo.ArgumentList.Add(tarXzPath);
        proceso.StartInfo.ArgumentList.Add("-C");
        proceso.StartInfo.ArgumentList.Add(destino);
        proceso.StartInfo.UseShellExecute = false;
        proceso.Start();
        proceso.WaitForExit();

        if (proceso.ExitCode != 0)
            throw new InvalidOperationException($"Fallo al extraer con tar (código {proceso.ExitCode}). ¿Está 'tar' instalado?");
    }

    private static string? BuscarArchivoRecursivo(string dir, string nombre) => Directory.EnumerateFiles(dir, nombre, SearchOption.AllDirectories).FirstOrDefault();

    private static void OtorgarPermisoEjecucionEstatico(string ruta)
    {
        using var proceso = new System.Diagnostics.Process();
        proceso.StartInfo.FileName = "chmod";
        proceso.StartInfo.ArgumentList.Add("+x");
        proceso.StartInfo.ArgumentList.Add(ruta);
        proceso.StartInfo.UseShellExecute = false;
        proceso.Start();
        proceso.WaitForExit();
    }

    public void Dispose() => _http.Dispose();

    private sealed class ReleaseGitHub
    {
        [JsonPropertyName("assets")]
        public AssetGitHub[] Assets { get; set; } = [];
    }

    private sealed class AssetGitHub
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string DownloadUrl { get; set; } = string.Empty;
    }
}