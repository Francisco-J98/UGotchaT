#nullable enable
using Godot;
using System;
using System.IO;
using System.Diagnostics;

namespace UGotchaT.Nucleo;

public sealed class BinariosManager
{
    public enum Plataforma { Windows, Linux }

    public readonly record struct RutasBinarios(string YtDlp, string Ffmpeg, string Ffprobe);

    private const string CarpetaUsuario = "user://Binarios";
    private const int TamanoChunk = 1 << 20;

    private const UnixFileMode Modo755 =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    public Plataforma PlataformaActual { get; } = OS.GetName() switch
    {
        "Windows" => Plataforma.Windows,
        "Linux" or "FreeBSD" or "NetBSD" or "OpenBSD" or "BSD" => Plataforma.Linux,
        var otro => throw new PlatformNotSupportedException($"Sistema Operativo no soportado ({otro})")
    };

    public RutasBinarios GarantizarBinarios()
    {
        string dirUsuario = ProjectSettings.GlobalizePath(CarpetaUsuario);
        Directory.CreateDirectory(dirUsuario);

        (string origen, string ytDlp, string ffmpeg, string ffprobe) = PlataformaActual switch
        {
            Plataforma.Windows => ("res://Binarios/BinariosWindowsBase", "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe"),
            Plataforma.Linux => ("res://Binarios/BinariosLinuxBase", "yt-dlp_linux", "ffmpeg", "ffprobe"),
            _ => throw new UnreachableException()
        };

        var rutas = new RutasBinarios(
            CopiarSiNoExiste(origen, ytDlp, dirUsuario),
            CopiarSiNoExiste(origen, ffmpeg, dirUsuario),
            CopiarSiNoExiste(origen, ffprobe, dirUsuario));

        if (PlataformaActual == Plataforma.Linux)
        {
            OtorgarPermisoEjecucion(rutas.YtDlp);
            OtorgarPermisoEjecucion(rutas.Ffmpeg);
            OtorgarPermisoEjecucion(rutas.Ffprobe);
        }

        return rutas;
    }

    private static string CopiarSiNoExiste(string carpetaRes, string nombre, string dirUsuario)
    {
        string destino = Path.Combine(dirUsuario, nombre);
        if (File.Exists(destino))
            return destino;

        string origenRes = $"{carpetaRes}/{nombre}";
        using var origen = Godot.FileAccess.Open(origenRes, Godot.FileAccess.ModeFlags.Read)
            ?? throw new FileNotFoundException($"Binario base no encontrado en {origenRes}. Error: {Godot.FileAccess.GetOpenError()}");

        string tmp = destino + ".tmp";
        using (var salida = File.Create(tmp))
        {
            long restante = (long)origen.GetLength();
            while (restante > 0)
            {
                byte[] chunk = origen.GetBuffer(Math.Min(restante, TamanoChunk));
                if (chunk.Length == 0) break;
                salida.Write(chunk);
                restante -= chunk.Length;
            }
        }

        File.Move(tmp, destino, overwrite: true);
        return destino;
    }

    internal static void OtorgarPermisoEjecucion(string ruta) => File.SetUnixFileMode(ruta, Modo755);
}