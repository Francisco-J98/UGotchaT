#nullable enable
using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Net.Http.Json;
using System.Diagnostics;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace UGotchaT;

/// <summary>Descarga la última versión de yt-dlp (con verificación SHA-256) y de ffmpeg/ffprobe a user://Binarios.</summary>
public static class ActualizadorService
{
    // Un único HttpClient para toda la vida de la app (patrón recomendado: sin agotamiento de sockets).
    private static readonly HttpClient _http = CrearCliente();

    private const string UrlReleaseYtDlp = "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";
    private const string UrlFfmpegWindows = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private const string UrlFfmpegLinux = "https://johnvansickle.com/ffmpeg/releases/ffmpeg-release-amd64-static.tar.xz";

    private static HttpClient CrearCliente()
    {
        var cliente = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        cliente.DefaultRequestHeaders.UserAgent.ParseAdd("UGotchaT/1.0");
        return cliente;
    }

    public static async Task ActualizarTodoAsync(RutasBinarios rutas, Progreso progreso, CancellationToken ct)
    {
        Plataforma plataforma = Utilidades.PlataformaActual;
        Directory.CreateDirectory(Path.GetDirectoryName(rutas.YtDlp)!);

        progreso.Publicar(0.0, "Consultando última versión de yt-dlp...");
        await ActualizarYtDlpAsync(rutas.YtDlp, plataforma, progreso, ct);

        progreso.Publicar(0.5, "Descargando ffmpeg/ffprobe...");
        await ActualizarFfmpegAsync(rutas, plataforma, progreso, ct);

        progreso.Publicar(1.0, "Actualización completada.");
    }

    private static async Task ActualizarYtDlpAsync(string destino, Plataforma plataforma, Progreso progreso, CancellationToken ct)
    {
        ReleaseGitHub release = await ObtenerReleaseYtDlpAsync(ct);

        string nombre = plataforma == Plataforma.Windows ? "yt-dlp.exe" : "yt-dlp_linux";
        var asset = Array.Find(release.Assets, a => a.Name == nombre) ?? throw new InvalidOperationException($"No se encontró el asset '{nombre}' en la release.");
        var sumas = Array.Find(release.Assets, a => a.Name is "SHA2-256SUMS" or "SHA2-256SUMS.txt");

        string temporal = await DescargarArchivoAsync(asset.DownloadUrl, destino, progreso, 0.0, 0.45, ct);

        try
        {
            if (sumas is not null)
            {
                progreso.Publicar(0.47, "Verificando integridad de yt-dlp...");
                if (!await VerificarChecksumAsync(temporal, sumas.DownloadUrl, nombre, ct))
                    throw new InvalidOperationException($"La suma de verificación de '{nombre}' no coincide. Descarga descartada por seguridad.");
            }

            File.Move(temporal, destino, overwrite: true);
        }
        catch
        {
            Utilidades.BorrarSilencioso(temporal);
            throw;
        }

        if (plataforma == Plataforma.Linux)
            Utilidades.OtorgarPermisoEjecucion(destino);
    }

    private static async Task<ReleaseGitHub> ObtenerReleaseYtDlpAsync(CancellationToken ct)
    {
        using var peticion = new HttpRequestMessage(HttpMethod.Get, UrlReleaseYtDlp);
        peticion.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var respuesta = await _http.SendAsync(peticion, ct);

        if (!respuesta.IsSuccessStatusCode)
        {
            if (respuesta.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                bool rateLimit = respuesta.Headers.TryGetValues("X-RateLimit-Remaining", out var rem) && rem.FirstOrDefault() == "0";
                if (!rateLimit)
                    throw new InvalidOperationException("GitHub rechazó la petición (403). Prueba de nuevo más tarde.");

                string reinicio = respuesta.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out long epoch)
                    ? $" Podrás reintentar a partir de las {DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime():HH:mm}."
                    : "";
                throw new InvalidOperationException($"Límite de peticiones a GitHub alcanzado, prueba en unos minutos.{reinicio}");
            }

            throw new InvalidOperationException($"No se pudo consultar la última versión de yt-dlp (HTTP {(int)respuesta.StatusCode}).");
        }

        return await respuesta.Content.ReadFromJsonAsync<ReleaseGitHub>(ct) ?? throw new InvalidOperationException("Respuesta de GitHub vacía o con formato inesperado.");
    }

    private static async Task<bool> VerificarChecksumAsync(string archivo, string urlSumas, string nombre, CancellationToken ct)
    {
        string contenido = await _http.GetStringAsync(urlSumas, ct);

        string? hashEsperado = null;
        foreach (string linea in contenido.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] partes = linea.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (partes.Length == 2 && partes[1].TrimStart('*') == nombre)
            {
                hashEsperado = partes[0];
                break;
            }
        }

        if (hashEsperado is null)
            return false;

        await using var stream = File.OpenRead(archivo);
        string calculado = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        return string.Equals(hashEsperado, calculado, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task ActualizarFfmpegAsync(RutasBinarios rutas, Plataforma plataforma, Progreso progreso, CancellationToken ct)
    {
        bool win = plataforma == Plataforma.Windows;
        string url = win ? UrlFfmpegWindows : UrlFfmpegLinux;
        string baseTmp = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{Path.GetFileName(url)}");

        string paquete = await DescargarArchivoAsync(url, baseTmp, progreso, 0.5, 0.9, ct);
        string dirExtraccion = Path.Combine(Path.GetTempPath(), "ffmpeg_extract_" + Guid.NewGuid().ToString("N"));

        try
        {
            progreso.Publicar(0.92, "Extrayendo ffmpeg/ffprobe...");
            Directory.CreateDirectory(dirExtraccion);

            if (win)
                await Task.Run(() => ZipFile.ExtractToDirectory(paquete, dirExtraccion, overwriteFiles: true), ct);
            else
                await ExtraerTarXzAsync(paquete, dirExtraccion, ct);

            await Task.Run(() =>
            {
                Instalar(dirExtraccion, win ? "ffmpeg.exe" : "ffmpeg", rutas.Ffmpeg);
                Instalar(dirExtraccion, win ? "ffprobe.exe" : "ffprobe", rutas.Ffprobe);
            }, ct);

            if (!win)
            {
                Utilidades.OtorgarPermisoEjecucion(rutas.Ffmpeg);
                Utilidades.OtorgarPermisoEjecucion(rutas.Ffprobe);
            }
        }
        finally
        {
            Utilidades.BorrarSilencioso(paquete);
            try { Directory.Delete(dirExtraccion, recursive: true); } catch { /* best-effort */ }
        }
    }

    private static void Instalar(string dirOrigen, string nombre, string destino)
    {
        string origen = Directory.EnumerateFiles(dirOrigen, nombre, SearchOption.AllDirectories).FirstOrDefault() ?? throw new FileNotFoundException($"No se encontró {nombre} en el paquete descargado.");
        string tmp = destino + ".tmp";
        File.Copy(origen, tmp, overwrite: true);
        File.Move(tmp, destino, overwrite: true);
    }

    /// <summary>Descarga a <paramref name="destino"/>.tmp y devuelve esa ruta.</summary>
    private static async Task<string> DescargarArchivoAsync(string url, string destino, Progreso progreso, double inicio, double fin, CancellationToken ct)
    {
        string temporal = destino + ".tmp";

        try
        {
            using var respuesta = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            respuesta.EnsureSuccessStatusCode();

            long total = respuesta.Content.Headers.ContentLength ?? 0;
            string nombre = Path.GetFileName(destino);

            await using (var origen = await respuesta.Content.ReadAsStreamAsync(ct))
            await using (var salida = File.Create(temporal))
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    long leidoTotal = 0;
                    int ultimoPct = -1, leidos;

                    while ((leidos = await origen.ReadAsync(buffer, ct)) > 0)
                    {
                        await salida.WriteAsync(buffer.AsMemory(0, leidos), ct);
                        leidoTotal += leidos;

                        if (total <= 0) continue;
                        int pct = (int)(leidoTotal * 100 / total);
                        if (pct == ultimoPct) continue;
                        ultimoPct = pct;
                        progreso.Publicar(inicio + pct / 100.0 * (fin - inicio), $"Descargando {nombre}... {pct}%");
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            return temporal;
        }
        catch
        {
            Utilidades.BorrarSilencioso(temporal);
            throw;
        }
    }

    private static async Task ExtraerTarXzAsync(string tarXz, string destino, CancellationToken ct)
    {
        var info = new ProcessStartInfo("tar") { ArgumentList = { "-xJf", tarXz, "-C", destino } };
        int codigo = await Utilidades.EjecutarProcesoAsync(info, null, null, ct);
        if (codigo != 0)
            throw new InvalidOperationException($"Fallo al extraer con tar (código {codigo}). ¿Están 'tar' y 'xz' instalados?");
    }

    private sealed class ReleaseGitHub
    {
        [JsonPropertyName("assets")] public AssetGitHub[] Assets { get; set; } = [];
    }

    private sealed class AssetGitHub
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string DownloadUrl { get; set; } = "";
    }
}