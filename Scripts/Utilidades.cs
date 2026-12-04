#nullable enable
using Godot;
using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.ComponentModel;
using System.Threading.Tasks;

namespace UGotchaT;

public enum Plataforma { Windows, Linux }
public enum FormatoDescarga { Mp3, Mp4 }

public readonly record struct RutasBinarios(string YtDlp, string Ffmpeg, string Ffprobe);

/// <summary>
/// Buzón de progreso hilo-seguro: los hilos de trabajo publican y la UI consume una vez por frame.
/// Cientos de líneas por segundo de yt-dlp se colapsan en una sola actualización visual sin colas ni asignaciones.
/// </summary>
public sealed class Progreso
{
    private readonly Lock _cerrojo = new();
    private double _valor;
    private string _texto = "";
    private bool _cambiado;

    /// <param name="valor">0..1, o negativo para no tocar la barra.</param>
    public void Publicar(double valor, string texto)
    {
        lock (_cerrojo)
        {
            if (valor >= 0) _valor = Math.Clamp(valor, 0, 1);
            _texto = texto;
            _cambiado = true;
        }
    }

    public bool Consumir(out double valor, out string texto)
    {
        lock (_cerrojo)
        {
            valor = _valor;
            texto = _texto;
            bool cambiado = _cambiado;
            _cambiado = false;
            return cambiado;
        }
    }

    public void Reiniciar()
    {
        lock (_cerrojo) { _valor = 0; _texto = ""; _cambiado = false; }
    }
}

public static class Utilidades
{
    private const string CarpetaUsuario = "user://Binarios";
    private const string RutaAjustes = "user://ajustes.cfg";
    private const int TamanoChunkPck = 64 * 1024; // < 85 KB: nunca entra en el Large Object Heap

    private const UnixFileMode Modo755 =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    public static Plataforma PlataformaActual => OS.GetName() switch
    {
        "Windows" => Plataforma.Windows,
        "Linux" or "FreeBSD" or "NetBSD" or "OpenBSD" or "BSD" => Plataforma.Linux,
        var otro => throw new PlatformNotSupportedException($"Sistema operativo no soportado ({otro}).")
    };

    // ───────────────────────────── Binarios ─────────────────────────────

    private static (string subcarpeta, string ytDlp, string ffmpeg, string ffprobe) NombresBinarios() => PlataformaActual switch
    {
        Plataforma.Windows => ("BinariosWindowsBase", "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe"),
        _ => ("BinariosLinuxBase", "yt-dlp_linux", "ffmpeg", "ffprobe"),
    };

    /// <summary>Rutas definitivas (escribibles y actualizables) en user://Binarios.</summary>
    public static RutasBinarios RutasUsuario()
    {
        var (_, yt, ff, fp) = NombresBinarios();
        string dir = ProjectSettings.GlobalizePath(CarpetaUsuario);
        return new RutasBinarios(Path.Combine(dir, yt), Path.Combine(dir, ff), Path.Combine(dir, fp));
    }

    public static bool BinariosPresentes(in RutasBinarios r) =>
        File.Exists(r.YtDlp) && File.Exists(r.Ffmpeg) && File.Exists(r.Ffprobe);

    /// <summary>
    /// Copia a user:// los binarios que falten. Orden de búsqueda del origen:
    /// 1) Carpeta "Binarios/&lt;plataforma&gt;" junto al ejecutable exportado (recomendado: no infla el .pck).
    /// 2) res://Binarios en el editor (ruta real en disco).
    /// 3) res://Binarios dentro del .pck exportado (requiere el filtro de exportación "Binarios/*").
    /// </summary>
    public static Task PrepararBinariosAsync(RutasBinarios rutas, Progreso progreso, CancellationToken ct)
    {
        // Las APIs de Godot se consultan aquí, en el hilo principal; el trabajo pesado va al pool.
        var (sub, yt, ff, fp) = NombresBinarios();
        string dirExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", "Binarios", sub);
        bool editor = OS.HasFeature("editor");
        string res = $"res://Binarios/{sub}";
        string dirRes = editor ? ProjectSettings.GlobalizePath(res) : "";

        return Task.Run(async () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(rutas.YtDlp)!);
            (string nombre, string destino)[] lista = [(yt, rutas.YtDlp), (ff, rutas.Ffmpeg), (fp, rutas.Ffprobe)];

            for (int i = 0; i < lista.Length; i++)
            {
                var (nombre, destino) = lista[i];
                if (!File.Exists(destino))
                {
                    progreso.Publicar((double)i / lista.Length, $"Preparando {nombre} ({i + 1}/{lista.Length})...");

                    string externo = Path.Combine(dirExe, nombre);
                    string enEditor = editor ? Path.Combine(dirRes, nombre) : "";

                    if (File.Exists(externo)) await CopiarAtomicoAsync(externo, destino, ct);
                    else if (editor && File.Exists(enEditor)) await CopiarAtomicoAsync(enEditor, destino, ct);
                    else CopiarDesdePck($"{res}/{nombre}", destino, ct);
                }

                OtorgarPermisoEjecucion(destino);
            }

            progreso.Publicar(1, "");
        }, ct);
    }

    private static async Task CopiarAtomicoAsync(string origen, string destino, CancellationToken ct)
    {
        string tmp = destino + ".tmp";
        try
        {
            await using (var o = new FileStream(origen, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var d = new FileStream(tmp, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                await o.CopyToAsync(d, ct); // buffer interno del ArrayPool: sin presión sobre el GC

            File.Move(tmp, destino, overwrite: true);
        }
        catch
        {
            BorrarSilencioso(tmp);
            throw;
        }
    }

    private static void CopiarDesdePck(string origenRes, string destino, CancellationToken ct)
    {
        string tmp = destino + ".tmp";
        try
        {
            using (var origen = Godot.FileAccess.Open(origenRes, Godot.FileAccess.ModeFlags.Read)
                ?? throw new FileNotFoundException($"No se encontró {origenRes}. Coloca la carpeta \"Binarios\" junto al ejecutable o añade \"Binarios/*\" al filtro de exportación."))
            using (var salida = File.Create(tmp))
            {
                long restante = (long)origen.GetLength();
                while (restante > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] chunk = origen.GetBuffer(Math.Min(restante, TamanoChunkPck));
                    if (chunk.Length == 0) break;
                    salida.Write(chunk);
                    restante -= chunk.Length;
                }
            }

            File.Move(tmp, destino, overwrite: true);
        }
        catch
        {
            BorrarSilencioso(tmp);
            throw;
        }
    }

    public static void OtorgarPermisoEjecucion(string ruta)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(ruta, Modo755);
    }

    // ───────────────────────────── Procesos ─────────────────────────────

    /// <summary>
    /// Lanza un proceso externo, lee stdout/stderr de forma asíncrona y, si se cancela, mata el árbol completo
    /// (yt-dlp → ffmpeg). Devuelve el código de salida; lanza OperationCanceledException si se canceló.
    /// </summary>
    public static async Task<int> EjecutarProcesoAsync(ProcessStartInfo info, DataReceivedEventHandler? alSalir, DataReceivedEventHandler? alError, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = alSalir is not null;
        info.RedirectStandardError = alError is not null;

        using var proceso = new Process { StartInfo = info };
        if (alSalir is not null) proceso.OutputDataReceived += alSalir;
        if (alError is not null) proceso.ErrorDataReceived += alError;

        try
        {
            try { proceso.Start(); }
            catch (Win32Exception ex)
            {
                throw new InvalidOperationException($"No se pudo ejecutar \"{Path.GetFileName(info.FileName)}\" ({ex.Message}). Pulsa «Actualizar binarios» para reinstalar los binarios.", ex);
            }

            if (alSalir is not null) proceso.BeginOutputReadLine();
            if (alError is not null) proceso.BeginErrorReadLine();

            using (ct.UnsafeRegister(static p => MatarArbol((Process)p!), proceso))
                await proceso.WaitForExitAsync(CancellationToken.None); // espera también al EOF de stdout/stderr

            ct.ThrowIfCancellationRequested();
            return proceso.ExitCode;
        }
        finally
        {
            if (alSalir is not null) proceso.OutputDataReceived -= alSalir;
            if (alError is not null) proceso.ErrorDataReceived -= alError;
        }
    }

    private static void MatarArbol(Process proceso)
    {
        try { if (!proceso.HasExited) proceso.Kill(entireProcessTree: true); }
        catch { /* ya terminado o sin permisos: nada más que hacer */ }
    }

    // ───────────────────────────── Validación ─────────────────────────────

    /// <summary>Acepta http/https con dominio; si falta el esquema, asume https.</summary>
    public static bool ValidarUrl(string texto, out string url)
    {
        url = texto.Trim();
        if (url.Length == 0 || url.Contains(' ')) return false;
        if (!url.Contains("://")) url = "https://" + url;

        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.Host.Contains('.');
    }

    public static bool CarpetaEscribible(string carpeta)
    {
        if (string.IsNullOrWhiteSpace(carpeta)) return false;
        string prueba = Path.Combine(carpeta, ".ugotchat_test");
        try
        {
            Directory.CreateDirectory(carpeta);
            File.WriteAllBytes(prueba, []);
            File.Delete(prueba);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Convierte la última línea "ERROR:" de yt-dlp en un mensaje claro para el usuario.</summary>
    public static string TraducirErrorYtDlp(string? linea, int codigo)
    {
        if (string.IsNullOrEmpty(linea)) return $"yt-dlp terminó con código {codigo}.";

        if (Tiene(linea, "Unsupported URL")) return "El enlace no es compatible o no apunta a un vídeo.";
        if (Tiene(linea, "Private video") || Tiene(linea, "Sign in") || Tiene(linea, "members-only")) return "El vídeo es privado o requiere iniciar sesión.";
        if (Tiene(linea, "Video unavailable") || Tiene(linea, "removed") || Tiene(linea, "not available")) return "El vídeo no está disponible (borrado o bloqueado en tu región).";
        if (Tiene(linea, "HTTP Error 403")) return "El servidor rechazó la descarga (403). Pulsa «Actualizar binarios» para renovar yt-dlp.";
        if (Tiene(linea, "HTTP Error 429")) return "Demasiadas peticiones. Espera unos minutos y vuelve a intentarlo.";
        if (Tiene(linea, "getaddrinfo") || Tiene(linea, "name resolution") || Tiene(linea, "Name or service") ||
            Tiene(linea, "timed out") || Tiene(linea, "Unable to download webpage") || Tiene(linea, "Connection"))
            return "Error de red. Comprueba tu conexión a internet.";
        if (Tiene(linea, "ffmpeg") || Tiene(linea, "ffprobe")) return "Fallo de ffmpeg al convertir. Pulsa «Actualizar binarios» para reinstalarlo.";
        if (Tiene(linea, "No space left")) return "No queda espacio en el disco de destino.";
        if (Tiene(linea, "Permission denied")) return "Sin permisos de escritura en la carpeta de destino.";

        return linea.StartsWith("ERROR: ", StringComparison.Ordinal) ? linea[7..] : linea;
    }

    private static bool Tiene(string texto, string fragmento) => texto.Contains(fragmento, StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── UI / ajustes ─────────────────────────────

    public static string EscaparBbcode(string texto) => texto.Replace("[", "[lb]");

    public static string Coloreado(string texto, string color) => $"[color={color}]{EscaparBbcode(texto)}[/color]";

    public static void BorrarSilencioso(string ruta)
    {
        try { File.Delete(ruta); } catch { /* best-effort */ }
    }

    public static string CargarCarpetaDestino()
    {
        using var cfg = new ConfigFile();
        string porDefecto = OS.GetSystemDir(OS.SystemDir.Downloads);
        if (cfg.Load(RutaAjustes) != Error.Ok) return porDefecto;

        string carpeta = cfg.GetValue("descarga", "carpeta", porDefecto).AsString();
        return Directory.Exists(carpeta) ? carpeta : porDefecto;
    }

    public static void GuardarCarpetaDestino(string carpeta)
    {
        using var cfg = new ConfigFile();
        cfg.Load(RutaAjustes); // si no existe, se crea al guardar
        cfg.SetValue("descarga", "carpeta", carpeta);
        cfg.Save(RutaAjustes);
    }
}
