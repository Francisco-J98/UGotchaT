#nullable enable
using System;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace UGotchaT.Nucleo;

public enum FormatoDescarga { Mp3, Mp4 }

public sealed partial class DescargaService
{
    [GeneratedRegex(@"\[download\]\s+(\d{1,3}(?:\.\d+)?)%")]
    private static partial Regex RegexProgreso();

    private static readonly string[] ArgsMp3 = ["-x", "--audio-format", "mp3", "--audio-quality", "0"];
    private static readonly string[] ArgsMp4 = ["-f", "bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/b", "--merge-output-format", "mp4"];

    public async Task DescargarAsync(BinariosManager.RutasBinarios rutas, string url, FormatoDescarga formato, string carpetaSalida, IProgress<(double progreso, string mensaje)> progreso, CancellationToken ct = default)
    {
        string[] argsFormato = formato switch
        {
            FormatoDescarga.Mp3 => ArgsMp3,
            FormatoDescarga.Mp4 => ArgsMp4,
            _ => throw new ArgumentOutOfRangeException(nameof(formato))
        };

        using var proceso = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = rutas.YtDlp,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            }
        };

        var args = proceso.StartInfo.ArgumentList;
        args.Add("--newline");
        args.Add("--ffmpeg-location");
        args.Add(rutas.Ffmpeg);
        args.Add("-o");
        args.Add(Path.Combine(carpetaSalida, "%(playlist&{}/|)s%(title)s.%(ext)s"));
        foreach (string a in argsFormato)
            args.Add(a);
        args.Add("--");
        args.Add(url);

        proceso.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            var m = RegexProgreso().Match(e.Data);
            double pct = m.Success && double.TryParse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out double v) ? v / 100.0 : -1;
            progreso.Report((pct, e.Data));
        };
        proceso.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) progreso.Report((-1, $"[stderr] {e.Data}"));
        };

        using var registro = ct.Register(static p =>
        {
            var pr = (Process)p!;
            try { if (!pr.HasExited) pr.Kill(entireProcessTree: true); } catch { /* ya terminado */ }
        }, proceso);

        proceso.Start();
        proceso.BeginOutputReadLine();
        proceso.BeginErrorReadLine();

        await proceso.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();

        if (proceso.ExitCode != 0)
            throw new InvalidOperationException($"yt-dlp terminó con código {proceso.ExitCode}. Algún vídeo pudo fallar (privado, borrado o bloqueado).");
    }
}