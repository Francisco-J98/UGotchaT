#nullable enable
using System;
using System.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace UGotchaT.Nucleo
{
    public enum FormatoDescarga { Mp3, Mp4 }

    public sealed partial class DescargaService
    {
        [GeneratedRegex(@"\[download\]\s+(\d{1,3}(?:\.\d+)?)%")]
        private static partial Regex RegexProgreso();

        public async Task DescargarAsync(BinariosManager.RutasBinarios rutas, string url, FormatoDescarga formato, string carpetaSalida, IProgress<(double progreso, string mensaje)> progreso, CancellationToken ct = default)
        {
            string argsFormato = formato switch
            {
                FormatoDescarga.Mp3 => "-x --audio-format mp3 --audio-quality 0 --no-keep-video",
                FormatoDescarga.Mp4 => "-f \"bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/b\" --merge-output-format mp4",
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
                },
                EnableRaisingEvents = true
            };

            proceso.StartInfo.ArgumentList.Add("--ffmpeg-location");
            proceso.StartInfo.ArgumentList.Add(rutas.Ffmpeg);
            proceso.StartInfo.ArgumentList.Add("-o");
            proceso.StartInfo.ArgumentList.Add($"{carpetaSalida}/%(title)s.%(ext)s");
			
            foreach (string arg in argsFormato.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                proceso.StartInfo.ArgumentList.Add(arg);
				
            proceso.StartInfo.ArgumentList.Add(url);
            var tcs = new TaskCompletionSource();
			
            proceso.OutputDataReceived += (_, e) =>{
                if (e.Data is null)
                    return;
                var m = RegexProgreso().Match(e.Data);
                if (m.Success && double.TryParse(m.Groups[1].Value, out double pct))
                    progreso.Report((pct / 100.0, e.Data));
                else
                    progreso.Report((-1, e.Data));
            };
			
            proceso.ErrorDataReceived += (_, e) =>{
                if (e.Data is not null) progreso.Report((-1, $"[stderr] {e.Data}"));
            };
			
            proceso.Exited += (_, _) => tcs.TrySetResult();

            using var registroCancelacion = ct.Register(() =>{
                try { if (!proceso.HasExited) proceso.Kill(entireProcessTree: true); } catch { /* ya terminado */ }
            });

            proceso.Start();
            proceso.BeginOutputReadLine();
            proceso.BeginErrorReadLine();

            await tcs.Task;
            ct.ThrowIfCancellationRequested();

            if (proceso.ExitCode != 0)
                throw new InvalidOperationException($"yt-dlp terminó con código {proceso.ExitCode}.");
        }
    }
}