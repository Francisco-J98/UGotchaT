#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace UGotchaT;

public static partial class DescargaService
{
    [GeneratedRegex(@"^\[download\]\s+(\d{1,3}(?:\.\d+)?)%")]
    private static partial Regex RegexPorcentaje();

    [GeneratedRegex(@"^\[download\] Downloading item (\d+) of (\d+)")]
    private static partial Regex RegexElemento();

    [GeneratedRegex(@"^\[download\] Destination: (.+)$")]
    private static partial Regex RegexDestino();

    [GeneratedRegex(@"\.f\d+\.\w+$")]
    private static partial Regex RegexIntermedio();

    private static readonly string[] ArgsMp3 = ["-x", "--audio-format", "mp3", "--audio-quality", "0"];
    private static readonly string[] ArgsMp4 = ["-f", "bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/bv*+ba/b", "--merge-output-format", "mp4"];

    public static async Task DescargarAsync(RutasBinarios rutas, string url, FormatoDescarga formato, string carpetaSalida, Progreso progreso, CancellationToken ct)
    {
        var info = new ProcessStartInfo(rutas.YtDlp)
        {
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";

        var args = info.ArgumentList;
        args.Add("--newline");
        args.Add("--no-mtime");
        args.Add("--ffmpeg-location");
        args.Add(rutas.Ffmpeg); // yt-dlp busca ffprobe en la misma carpeta
        args.Add("-o");
        args.Add(Path.Combine(carpetaSalida, "%(playlist&{}/|)s%(title)s.%(ext)s"));
        foreach (string a in formato == FormatoDescarga.Mp3 ? ArgsMp3 : ArgsMp4)
            args.Add(a);
        args.Add("--");
        args.Add(url);

        // Estado local: stdout y stderr llegan en hilos distintos, pero cada variable sólo la escribe uno de ellos
        // y se lee tras WaitForExitAsync (que espera al EOF de ambos streams).
        int elemento = 1, total = 1;
        string? ultimoError = null;
        var destinos = new List<string>(4);

        void AlSalir(object _, DataReceivedEventArgs e)
        {
            string? linea = e.Data;
            if (string.IsNullOrEmpty(linea)) return;

            Match m;
            if ((m = RegexPorcentaje().Match(linea)).Success &&
                double.TryParse(m.Groups[1].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
            {
                string prefijo = total > 1 ? $"[{elemento}/{total}] " : "";
                progreso.Publicar((elemento - 1 + pct / 100.0) / total, prefijo + linea[11..].Trim());
            }
            else if ((m = RegexElemento().Match(linea)).Success)
            {
                elemento = int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
                total = Math.Max(1, int.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture));
                progreso.Publicar((elemento - 1.0) / total, $"Elemento {elemento} de {total}...");
            }
            else if ((m = RegexDestino().Match(linea)).Success)
            {
                destinos.Add(m.Groups[1].Value);
                progreso.Publicar(-1, "Descargando " + Path.GetFileName(m.Groups[1].Value));
            }
            else if (linea.StartsWith("[ExtractAudio]", StringComparison.Ordinal))
                progreso.Publicar(-1, "Convirtiendo a MP3...");
            else if (linea.StartsWith("[Merger]", StringComparison.Ordinal))
                progreso.Publicar(-1, "Uniendo vídeo y audio...");
        }

        void AlError(object _, DataReceivedEventArgs e)
        {
            if (e.Data is { } linea && linea.StartsWith("ERROR:", StringComparison.Ordinal))
                ultimoError = linea;
        }

        progreso.Publicar(0, "Conectando...");

        int codigo;
        try
        {
            codigo = await Utilidades.EjecutarProcesoAsync(info, AlSalir, AlError, ct);
        }
        catch (OperationCanceledException)
        {
            LimpiarParciales(destinos);
            throw;
        }

        if (codigo != 0)
            throw new InvalidOperationException(Utilidades.TraducirErrorYtDlp(ultimoError, codigo));
    }

    /// <summary>Borra los .part/.ytdl y los streams intermedios (title.f137.mp4) que deja una descarga cancelada.</summary>
    private static void LimpiarParciales(List<string> destinos)
    {
        foreach (string d in destinos)
        {
            Utilidades.BorrarSilencioso(d + ".part");
            Utilidades.BorrarSilencioso(d + ".ytdl");
            if (RegexIntermedio().IsMatch(d)) Utilidades.BorrarSilencioso(d);
        }
    }
}
