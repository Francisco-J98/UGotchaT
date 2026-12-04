#nullable enable
using Godot;
using System;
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
    [Export] private Button _btnCancelar = null!;
    [Export] private Button _btnAtras = null!;
    [Export] private Button _btnCarpeta = null!;
    [Export] private Label _textoCarpeta = null!;
    [Export] private FileDialog _dialogoCarpeta = null!;
    [Export] private ProgressBar _barraDescarga = null!;
    [Export] private RichTextLabel _mensajeDescarga = null!;

    private const string ColorOk = "#6fcf73";
    private const string ColorError = "#ff6b6b";
    private const string ColorAviso = "#f2c94c";
    private const double SuavizadoBarra = 12.0;

    private readonly Progreso _progreso = new();
    private RutasBinarios _rutas;
    private string _carpetaSalida = "";
    private CancellationTokenSource? _cts;
    private ProgressBar? _barraActiva;
    private RichTextLabel? _textoActivo;
    private double _objetivoBarra;
    private bool _cerrando;

    public override void _Ready()
    {
        GetWindow().MinSize = new Vector2I(760, 560);
        SetProcess(false);
        CambiarPantalla(intro: true);
        _btnCancelar.Visible = false;

        _mensajeDescarga.MetaClicked += OnMetaClicked;
        _btnEntrar.Pressed += OnEntrarPresionado;
        _btnActualizar.Pressed += OnActualizarPresionado;
        _btnSalir.Pressed += OnSalirPresionado;
        _btnAtras.Pressed += OnAtrasPresionado;
        _btnMP3.Pressed += OnMp3Presionado;
        _btnMP4.Pressed += OnMp4Presionado;
        _btnCancelar.Pressed += OnCancelarPresionado;
        _btnCarpeta.Pressed += OnCarpetaPresionado;
        _dialogoCarpeta.DirSelected += OnCarpetaElegida;

        _carpetaSalida = Utilidades.CargarCarpetaDestino();
        _textoCarpeta.Text = _carpetaSalida;

        try
        {
            _rutas = Utilidades.RutasUsuario();
            _ = PrepararBinariosAsync();
        }
        catch (Exception ex)
        {
            _btnEntrar.Disabled = _btnActualizar.Disabled = true;
            _mensajeActualizacion.Text = Utilidades.Coloreado(ex.Message, ColorError);
        }
    }

    public override void _ExitTree()
    {
        _cerrando = true;
        _cts?.Cancel(); // mata yt-dlp/ffmpeg/tar y aborta descargas HTTP en curso

        _mensajeDescarga.MetaClicked -= OnMetaClicked;
        _btnEntrar.Pressed -= OnEntrarPresionado;
        _btnActualizar.Pressed -= OnActualizarPresionado;
        _btnSalir.Pressed -= OnSalirPresionado;
        _btnAtras.Pressed -= OnAtrasPresionado;
        _btnMP3.Pressed -= OnMp3Presionado;
        _btnMP4.Pressed -= OnMp4Presionado;
        _btnCancelar.Pressed -= OnCancelarPresionado;
        _btnCarpeta.Pressed -= OnCarpetaPresionado;
        _dialogoCarpeta.DirSelected -= OnCarpetaElegida;
    }

    /// <summary>Vuelca el último progreso publicado por el hilo de trabajo (una vez por frame) y suaviza la barra.</summary>
    public override void _Process(double delta)
    {
        if (_barraActiva is null || _textoActivo is null) return;

        if (_progreso.Consumir(out double valor, out string texto))
        {
            _objetivoBarra = valor * 100.0;
            if (_objetivoBarra < _barraActiva.Value) _barraActiva.Value = _objetivoBarra; // nuevo stream: sin animar hacia atrás
            _textoActivo.Text = Utilidades.EscaparBbcode(texto);
        }

        _barraActiva.Value += (_objetivoBarra - _barraActiva.Value) * Math.Min(1.0, delta * SuavizadoBarra);
    }

    // ───────────────────────────── Señales ─────────────────────────────

    private void OnMetaClicked(Variant ruta) => OS.ShellOpen(ruta.AsString());
    private void OnSalirPresionado() => GetTree().Quit();
    private void OnEntrarPresionado() => CambiarPantalla(intro: false);
    private void OnAtrasPresionado() => CambiarPantalla(intro: true);
    private void OnMp3Presionado() => _ = DescargarAsync(FormatoDescarga.Mp3);
    private void OnMp4Presionado() => _ = DescargarAsync(FormatoDescarga.Mp4);
    private void OnCancelarPresionado() => _cts?.Cancel();

    private void OnActualizarPresionado()
    {
        if (_cts is not null) _cts.Cancel(); // durante la actualización este botón actúa como «Cancelar»
        else _ = ActualizarAsync();
    }

    private void OnCarpetaPresionado()
    {
        _dialogoCarpeta.CurrentDir = _carpetaSalida;
        _dialogoCarpeta.PopupCentered();
    }

    private void OnCarpetaElegida(string carpeta)
    {
        _carpetaSalida = carpeta;
        _textoCarpeta.Text = carpeta;
        Utilidades.GuardarCarpetaDestino(carpeta);
    }

    private void CambiarPantalla(bool intro)
    {
        CtrlIntro.Visible = intro;
        CtrlAplicacion.Visible = !intro;
    }

    // ───────────────────────────── Operaciones ─────────────────────────────

    private async Task PrepararBinariosAsync()
    {
        _btnEntrar.Disabled = _btnActualizar.Disabled = true;
        await EjecutarAsync(_barraActualizacion, _mensajeActualizacion, (p, ct) => Utilidades.PrepararBinariosAsync(_rutas, p, ct));
        if (_cerrando) return;

        _btnActualizar.Disabled = false;
        _btnEntrar.Disabled = !Utilidades.BinariosPresentes(_rutas);
        if (_btnEntrar.Disabled)
            _mensajeActualizacion.Text += "\n" + Utilidades.Coloreado("Faltan binarios: pulsa «Actualizar binarios» para descargarlos.", ColorAviso);
    }

    private async Task ActualizarAsync()
    {
        _btnEntrar.Disabled = _btnSalir.Disabled = true;
        _btnActualizar.Text = "Cancelar";

        bool ok = await EjecutarAsync(_barraActualizacion, _mensajeActualizacion, (p, ct) => ActualizadorService.ActualizarTodoAsync(_rutas, p, ct));
        if (_cerrando) return;

        if (ok) _mensajeActualizacion.Text = Utilidades.Coloreado("Binarios actualizados correctamente.", ColorOk);
        _btnActualizar.Text = "Actualizar binarios";
        _btnSalir.Disabled = false;
        _btnEntrar.Disabled = !Utilidades.BinariosPresentes(_rutas);
    }

    private async Task DescargarAsync(FormatoDescarga formato)
    {
        if (_cts is not null) return;

        if (!Utilidades.ValidarUrl(_campoLink.Text, out string url))
        {
            _mensajeDescarga.Text = Utilidades.Coloreado("Introduce un enlace válido (http/https).", ColorError);
            return;
        }

        if (!Utilidades.CarpetaEscribible(_carpetaSalida))
        {
            _mensajeDescarga.Text = Utilidades.Coloreado("No se puede escribir en la carpeta de destino. Elige otra.", ColorError);
            return;
        }

        FijarOcupado(true);
        string carpeta = _carpetaSalida;

        bool ok = await EjecutarAsync(_barraDescarga, _mensajeDescarga, (p, ct) => DescargaService.DescargarAsync(_rutas, url, formato, carpeta, p, ct));
        if (_cerrando) return;

        if (ok)
        {
            _barraDescarga.Value = 100;
            _mensajeDescarga.Text = $"{Utilidades.Coloreado("Descarga completada. Guardado en:", ColorOk)}\n[url={carpeta}]{Utilidades.EscaparBbcode(carpeta)}[/url]";
            _campoLink.Text = "";
        }

        FijarOcupado(false);
    }

    private void FijarOcupado(bool ocupado)
    {
        _btnMP3.Disabled = _btnMP4.Disabled = _btnAtras.Disabled = _btnCarpeta.Disabled = ocupado;
        _campoLink.Editable = !ocupado;
        _btnCancelar.Visible = ocupado;
    }

    /// <summary>
    /// Plantilla común: crea y libera el CancellationTokenSource, activa el volcado de progreso por frame
    /// y convierte cancelaciones/errores en mensajes en pantalla. Devuelve true si terminó con éxito.
    /// Las continuaciones vuelven al hilo principal mediante el SynchronizationContext de Godot.
    /// </summary>
    private async Task<bool> EjecutarAsync(ProgressBar barra, RichTextLabel texto, Func<Progreso, CancellationToken, Task> operacion)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        _progreso.Reiniciar();
        _objetivoBarra = 0;
        barra.Value = 0;
        _barraActiva = barra;
        _textoActivo = texto;
        SetProcess(true);

        try
        {
            await operacion(_progreso, cts.Token);
            if (_progreso.Consumir(out double valor, out string ultimo)) // último estado aún sin pintar
            {
                barra.Value = valor * 100.0;
                texto.Text = Utilidades.EscaparBbcode(ultimo);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            if (!_cerrando) texto.Text = Utilidades.Coloreado("Operación cancelada.", ColorAviso);
            return false;
        }
        catch (Exception ex)
        {
            GD.PrintErr(ex.ToString());
            if (!_cerrando) texto.Text = Utilidades.Coloreado(ex.Message, ColorError);
            return false;
        }
        finally
        {
            _cts = null;
            _barraActiva = null;
            _textoActivo = null;
            if (!_cerrando) SetProcess(false);
        }
    }
}
