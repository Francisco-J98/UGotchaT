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

    private BinariosManager _binariosManager = null!;
    private ActualizadorService _actualizador = null!;
    private DescargaService _descargador = null!;
    private BinariosManager.RutasBinarios _rutas;

    private CancellationTokenSource? _ctsDescarga;
    private Task? _tareaDescargaActual;

    private CancellationTokenSource? _ctsActualizacion;

    public override void _Ready()
    {
        _binariosManager = new BinariosManager();
        _actualizador = new ActualizadorService();
        _descargador = new DescargaService();
        _rutas = _binariosManager.GarantizarBinarios();

        CtrlIntro.Visible = true;
        CtrlAplicacion.Visible = false;

        _mensajeDescarga.BbcodeEnabled = true;
        _mensajeDescarga.MetaClicked += ruta => OS.ShellShowInFileManager(ruta.AsString());

        _btnEntrar.Pressed += OnEntrarPresionado;
        _btnActualizar.Pressed += () => _ = OnActualizarPresionadoAsync();
        _btnSalir.Pressed += () => GetTree().Quit();
        _btnAtras.Pressed += OnAtrasPresionado;
        _btnMP3.Pressed += () => _ = IniciarDescargaAsync(FormatoDescarga.Mp3);
        _btnMP4.Pressed += () => _ = IniciarDescargaAsync(FormatoDescarga.Mp4);
    }

    private void OnEntrarPresionado()
    {
        CtrlIntro.Visible = false;
        CtrlAplicacion.Visible = true;
    }

    private void OnAtrasPresionado()
    {
        CtrlAplicacion.Visible = false;
        CtrlIntro.Visible = true;
    }

    private async Task OnActualizarPresionadoAsync()
    {
        _btnActualizar.Disabled = true;
        _btnEntrar.Disabled = true;
        _btnSalir.Disabled = true;

        if (_tareaDescargaActual is { IsCompleted: false })
        {
            _mensajeActualizacion.Text = "Deteniendo descarga en curso antes de actualizar...";
            _ctsDescarga?.Cancel();
            try { await _tareaDescargaActual; }
            catch (OperationCanceledException) { /* ESPERADO */ }
            catch { /* FIN */ }
        }

        _ctsActualizacion?.Cancel();
        _ctsActualizacion = new CancellationTokenSource();

        var progreso = new Progress<(double progreso, string mensaje)>(datos =>
        {
            if (datos.progreso >= 0)
                _barraActualizacion.Value = datos.progreso * 100.0;
            _mensajeActualizacion.Text = datos.mensaje;
        });

        try
        {
            await _actualizador.ActualizarTodoAsync(_rutas, _binariosManager.PlataformaActual, progreso, _ctsActualizacion.Token);
            _mensajeActualizacion.Text = "[color=green]Binarios actualizados correctamente.[/color]";
        }
		
        catch (OperationCanceledException)
        {
            _mensajeActualizacion.Text = "Actualización cancelada.";
        }
		
        catch (Exception ex)
        {
            _mensajeActualizacion.Text = $"[color=red]Error al actualizar: {ex.Message}[/color]";
            GD.PrintErr($"Error actualizando binarios: {ex}");
        }
		
        finally
        {
            _btnActualizar.Disabled = false;
            _btnEntrar.Disabled = false;
            _btnSalir.Disabled = false;
        }
    }

    private async Task IniciarDescargaAsync(FormatoDescarga formato)
    {
        string url = _campoLink.Text.Trim();
		
        if (string.IsNullOrEmpty(url))
        {
            _mensajeDescarga.Text = "[color=red]Introduce un enlace válido.[/color]";
            return;
        }

        _btnMP3.Disabled = true;
        _btnMP4.Disabled = true;
        _btnAtras.Disabled = true;
        
        _ctsDescarga?.Cancel();
        _ctsDescarga = new CancellationTokenSource();

        string carpetaSalida = OS.GetSystemDir(OS.SystemDir.Downloads);
        System.IO.Directory.CreateDirectory(carpetaSalida);

        var progreso = new Progress<(double progreso, string mensaje)>(datos =>
        {
            if (datos.progreso >= 0)
                _barraDescarga.Value = datos.progreso * 100.0;
            _mensajeDescarga.Text = datos.mensaje;
        });

        var tarea = _descargador.DescargarAsync(_rutas, url, formato, carpetaSalida, progreso, _ctsDescarga.Token);
        _tareaDescargaActual = tarea;

        try
        {
            await tarea;
            _mensajeDescarga.Text = $"[color=green]Descarga completada. Guardado en:[/color]\n[url={carpetaSalida}]{carpetaSalida}[/url]";
        }
		
        catch (OperationCanceledException)
        {
            _mensajeDescarga.Text = "Descarga cancelada.";
        }
		
        catch (Exception ex)
        {
            _mensajeDescarga.Text = $"[color=red]Error: {ex.Message}[/color]";
            GD.PrintErr($"Error en descarga: {ex}");
        }
		
        finally
        {
            _btnMP3.Disabled = false;
            _btnMP4.Disabled = false;
            _btnAtras.Disabled = false;
        }
    }

    public override void _ExitTree()
    {
        _ctsDescarga?.Cancel();
        _ctsActualizacion?.Cancel();
        _actualizador.Dispose();
    }
}