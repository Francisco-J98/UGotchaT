#nullable enable
using Godot;
using System;
using UGotchaT.Nucleo;
using System.Threading;
using System.Threading.Tasks;

namespace UGotchaT;

public partial class Aplicacion : Node
{
    [ExportGroup("Intro")]
    [Export] public Control CtrlIntro = null!;
    [ExportSubgroup("ElementosIntro")]
    [Export] private Button _btnEntrar = null!;
    [Export] private Button _btnActualizar = null!;
    [Export] private Button _btnSalir = null!;
    [Export] private ProgressBar _barraActualizacion = null!;
    [Export] private RichTextLabel _mensajeActualizacion = null!;

    [ExportGroup("Aplicación")]
    [Export] public Control CtrlAplicacion = null!;
    [ExportSubgroup("ElementosAplicacion")]
    [Export] private LineEdit _campoLink = null!;
    [Export] private Button _btnMP3 = null!;
    [Export] private Button _btnMP4 = null!;
    [Export] private Button _btnAtras = null!;
    [Export] private ProgressBar _barraDescarga = null!;
    [Export] private RichTextLabel _mensajeDescarga = null!;

    private readonly BinariosManager _binariosManager = new();
    private readonly ActualizadorService _actualizador = new();
    private readonly DescargaService _descargador = new();
    private BinariosManager.RutasBinarios _rutas;

    private CancellationTokenSource? _ctsDescarga;
    private CancellationTokenSource? _ctsActualizacion;

    public override void _Ready()
    {
        _rutas = _binariosManager.GarantizarBinarios();

        CambiarPantalla(intro: true);

        _mensajeDescarga.BbcodeEnabled = true;
        _mensajeActualizacion.BbcodeEnabled = true;

        _mensajeDescarga.MetaClicked += OnMetaClicked;
        _btnEntrar.Pressed += OnEntrarPresionado;
        _btnActualizar.Pressed += OnActualizarPresionado;
        _btnSalir.Pressed += OnSalirPresionado;
        _btnAtras.Pressed += OnAtrasPresionado;
        _btnMP3.Pressed += OnMp3Presionado;
        _btnMP4.Pressed += OnMp4Presionado;
    }

    public override void _ExitTree()
    {
        _mensajeDescarga.MetaClicked -= OnMetaClicked;
        _btnEntrar.Pressed -= OnEntrarPresionado;
        _btnActualizar.Pressed -= OnActualizarPresionado;
        _btnSalir.Pressed -= OnSalirPresionado;
        _btnAtras.Pressed -= OnAtrasPresionado;
        _btnMP3.Pressed -= OnMp3Presionado;
        _btnMP4.Pressed -= OnMp4Presionado;

        _ctsDescarga?.Cancel();
        _ctsActualizacion?.Cancel();
        _ctsDescarga?.Dispose();
        _ctsActualizacion?.Dispose();
        _actualizador.Dispose();
    }

    private void OnMetaClicked(Variant ruta) => OS.ShellShowInFileManager(ruta.AsString());
    private void OnSalirPresionado() => GetTree().Quit();
    private void OnActualizarPresionado() => _ = ActualizarAsync();
    private void OnMp3Presionado() => _ = DescargarAsync(FormatoDescarga.Mp3);
    private void OnMp4Presionado() => _ = DescargarAsync(FormatoDescarga.Mp4);
    private void OnEntrarPresionado() => CambiarPantalla(intro: false);
    private void OnAtrasPresionado() => CambiarPantalla(intro: true);

    private void CambiarPantalla(bool intro)
    {
        CtrlIntro.Visible = intro;
        CtrlAplicacion.Visible = !intro;
    }

    private static Progress<(double progreso, string mensaje)> CrearProgreso(ProgressBar barra, RichTextLabel etiqueta) => new(datos =>
    {
        if (datos.progreso >= 0)
            barra.Value = datos.progreso * 100.0;
        etiqueta.Text = datos.mensaje.Replace("[", "[lb]");
    });

    private async Task ActualizarAsync()
    {
        _btnActualizar.Disabled = _btnEntrar.Disabled = _btnSalir.Disabled = true;

        _ctsActualizacion?.Dispose();
        _ctsActualizacion = new CancellationTokenSource();

        try
        {
            await _actualizador.ActualizarTodoAsync(_rutas, _binariosManager.PlataformaActual, CrearProgreso(_barraActualizacion, _mensajeActualizacion), _ctsActualizacion.Token);
            _mensajeActualizacion.Text = "[color=green]Binarios actualizados correctamente.[/color]";
        }
        catch (OperationCanceledException)
        {
            _mensajeActualizacion.Text = "Actualización cancelada.";
        }
        catch (Exception ex)
        {
            _mensajeActualizacion.Text = $"[color=red]Error al actualizar: {ex.Message.Replace("[", "[lb]")}[/color]";
            GD.PrintErr($"Error actualizando binarios: {ex}");
        }
        finally
        {
            _btnActualizar.Disabled = _btnEntrar.Disabled = _btnSalir.Disabled = false;
        }
    }

    private async Task DescargarAsync(FormatoDescarga formato)
    {
        string url = _campoLink.Text.Trim();

        if (url.Length == 0)
        {
            _mensajeDescarga.Text = "[color=red]Introduce un enlace válido.[/color]";
            return;
        }

        _btnMP3.Disabled = _btnMP4.Disabled = _btnAtras.Disabled = true;

        _ctsDescarga?.Dispose();
        _ctsDescarga = new CancellationTokenSource();

        string carpetaSalida = OS.GetSystemDir(OS.SystemDir.Downloads);
        System.IO.Directory.CreateDirectory(carpetaSalida);

        try
        {
            await _descargador.DescargarAsync(_rutas, url, formato, carpetaSalida, CrearProgreso(_barraDescarga, _mensajeDescarga), _ctsDescarga.Token);
            _mensajeDescarga.Text = $"[color=green]Descarga completada. Guardado en:[/color]\n[url={carpetaSalida}]{carpetaSalida}[/url]";
            _campoLink.Text = $"";
        }
        catch (OperationCanceledException)
        {
            _mensajeDescarga.Text = "Descarga cancelada.";
        }
        catch (Exception ex)
        {
            _mensajeDescarga.Text = $"[color=red]Error: {ex.Message.Replace("[", "[lb]")}[/color]";
            GD.PrintErr($"Error en descarga: {ex}");
        }
        finally
        {
            _btnMP3.Disabled = _btnMP4.Disabled = _btnAtras.Disabled = false;
        }
    }
}