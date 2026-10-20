#nullable enable
using Godot;
using System;
using System.IO;
using System.Diagnostics;

namespace UGotchaT.Nucleo
{
    public sealed class BinariosManager
    {
        public enum Plataforma { Windows, Linux }

        public readonly record struct RutasBinarios(string YtDlp, string Ffmpeg, string Ffprobe);

        private const string CarpetaUsuario = "user://Binarios";

        public Plataforma PlataformaActual { get; }

        public BinariosManager()
        {
            PlataformaActual = OS.GetName() switch
            {
                "Windows" => Plataforma.Windows,
                "Linux" or "FreeBSD" or "NetBSD" or "OpenBSD" or "BSD" => Plataforma.Linux,
                var otro => throw new PlatformNotSupportedException($"Sistema Operativo no soportado ({otro})")
            };
        }

        public RutasBinarios GarantizarBinarios()
        {
            var dirUsuario = ProjectSettings.GlobalizePath(CarpetaUsuario);
            Directory.CreateDirectory(dirUsuario);

            (string origenCarpeta, string ytDlpNombre, string ffmpegNombre, string ffprobeNombre) = PlataformaActual switch
            {
                Plataforma.Windows => ("res://Binarios/BinariosWindowsBase", "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe"),
                Plataforma.Linux => ("res://Binarios/BinariosLinuxBase", "yt-dlp_linux", "ffmpeg", "ffprobe"),
                _ => throw new UnreachableException()
            };

            string ytDlpDestino = CopiarSiNoExiste(origenCarpeta, ytDlpNombre, dirUsuario);
            string ffmpegDestino = CopiarSiNoExiste(origenCarpeta, ffmpegNombre, dirUsuario);
            string ffprobeDestino = CopiarSiNoExiste(origenCarpeta, ffprobeNombre, dirUsuario);

            if (PlataformaActual == Plataforma.Linux)
            {
                OtorgarPermisoEjecucion(ytDlpDestino);
                OtorgarPermisoEjecucion(ffmpegDestino);
                OtorgarPermisoEjecucion(ffprobeDestino);
            }

            return new RutasBinarios(ytDlpDestino, ffmpegDestino, ffprobeDestino);
        }

        public RutasBinarios ObtenerRutasSinGarantizar()
        {
            var dirUsuario = ProjectSettings.GlobalizePath(CarpetaUsuario);
            return PlataformaActual switch
            {
                Plataforma.Windows => new RutasBinarios(Path.Combine(dirUsuario, "yt-dlp.exe"), Path.Combine(dirUsuario, "ffmpeg.exe"), Path.Combine(dirUsuario, "ffprobe.exe")),
                Plataforma.Linux => new RutasBinarios(Path.Combine(dirUsuario, "yt-dlp_linux"), Path.Combine(dirUsuario, "ffmpeg"), Path.Combine(dirUsuario, "ffprobe")),
                _ => throw new UnreachableException()
            };
        }

        private static string CopiarSiNoExiste(string origenCarpetaRes, string nombreArchivo, string dirUsuario)
        {
            string destino = Path.Combine(dirUsuario, nombreArchivo);
            if (File.Exists(destino))
                return destino;

            string origenRes = $"{origenCarpetaRes}/{nombreArchivo}";
            using var archivoOrigen = Godot.FileAccess.Open(origenRes, Godot.FileAccess.ModeFlags.Read);
            if (archivoOrigen is null)
                throw new FileNotFoundException($"Binario base no encontrado en {origenRes}. Error: {Godot.FileAccess.GetOpenError()}");

            byte[] datos = archivoOrigen.GetBuffer((long)archivoOrigen.GetLength());
            File.WriteAllBytes(destino, datos);
            return destino;
        }

        private static void OtorgarPermisoEjecucion(string rutaAbsoluta)
        {
            using var proceso = new Process();
            proceso.StartInfo.FileName = "chmod";
            proceso.StartInfo.ArgumentList.Add("+x");
            proceso.StartInfo.ArgumentList.Add(rutaAbsoluta);
            proceso.StartInfo.UseShellExecute = false;
            proceso.Start();
            proceso.WaitForExit();
        }
    }
}