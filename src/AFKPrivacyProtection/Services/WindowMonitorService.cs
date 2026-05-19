using System.Diagnostics;
using AFKPrivacyProtection.Interop;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Información inmutable propagada en cada evento de ventana relevante.
/// </summary>
public sealed record WindowEvent(
    IntPtr  Hwnd,
    string  ProcessName,
    string  WindowTitle,
    Win32WindowManager.RECT Bounds,
    uint    EventType,
    DateTime CapturedAtUtc);

/// <summary>
/// Motor central de Fase 1.
///
/// Registra hooks asíncronos del subsistema de eventos accesibles
/// (<see cref="Win32WindowManager.SetWinEventHook"/>) para detectar:
///   • Cambios de foco — <c>EVENT_SYSTEM_FOREGROUND</c>
///   • Movimientos / redimensiones — <c>EVENT_OBJECT_LOCATIONCHANGE</c>
///
/// Importante: este servicio NO toma decisiones de bloqueo, solo
/// emite eventos limpios al resto del sistema (Fase 2: GuardianOverlay,
/// Fase 3: State Machine AFK).
///
/// Hilo de ejecución:
///   El callback de WinEvent se entrega en el hilo que invocó
///   <see cref="Start"/>. En modo WPF, eso típicamente equivale al hilo
///   de UI, que ya posee un bucle de mensajes (Dispatcher) compatible
///   con la cola requerida por <c>WINEVENT_OUTOFCONTEXT</c>.
///   Nunca debe llamarse desde un hilo sin message pump.
/// </summary>
public sealed class WindowMonitorService : IDisposable
{
    // ----------------------------------------------------------------
    //  Eventos públicos
    // ----------------------------------------------------------------

    /// <summary>Se dispara cuando una nueva ventana toma el foreground.</summary>
    public event EventHandler<WindowEvent>? ForegroundChanged;

    /// <summary>Se dispara cuando una ventana se mueve o redimensiona.</summary>
    public event EventHandler<WindowEvent>? LocationChanged;

    /// <summary>Se dispara cuando ocurre un fallo no fatal en la callback.</summary>
    public event EventHandler<Exception>?   InternalError;

    // ----------------------------------------------------------------
    //  Estado interno
    // ----------------------------------------------------------------

    /// <summary>
    /// Mantenemos una referencia gestionada al delegado para evitar que
    /// el GC lo libere mientras el sistema operativo aún lo está usando
    /// como callback nativa. Sin esto, el callback nativo apuntaría a
    /// memoria invalidada → AccessViolation.
    /// </summary>
    private readonly Win32WindowManager.WinEventDelegate _callback;

    private IntPtr _foregroundHook;
    private IntPtr _locationHook;
    private bool   _disposed;
    private bool   _started;

    public WindowMonitorService()
    {
        _callback = OnWinEvent;
    }

    public bool IsRunning => _started && !_disposed;

    // ----------------------------------------------------------------
    //  Ciclo de vida
    // ----------------------------------------------------------------

    /// <summary>
    /// Registra los WinEventHooks en el SO. Debe invocarse desde un hilo
    /// con bucle de mensajes (en WPF: el hilo de UI). Es idempotente.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_started)
            return;

        _foregroundHook = Win32WindowManager.SetWinEventHook(
            eventMin:        Win32WindowManager.EVENT_SYSTEM_FOREGROUND,
            eventMax:        Win32WindowManager.EVENT_SYSTEM_FOREGROUND,
            hmodWinEventProc: IntPtr.Zero,
            lpfnWinEventProc: _callback,
            idProcess:       0,
            idThread:        0,
            dwFlags:         Win32WindowManager.WINEVENT_OUTOFCONTEXT
                            | Win32WindowManager.WINEVENT_SKIPOWNPROCESS);

        if (_foregroundHook == IntPtr.Zero)
            throw new InvalidOperationException(
                "No se pudo registrar el hook EVENT_SYSTEM_FOREGROUND.");

        _locationHook = Win32WindowManager.SetWinEventHook(
            eventMin:        Win32WindowManager.EVENT_OBJECT_LOCATIONCHANGE,
            eventMax:        Win32WindowManager.EVENT_OBJECT_LOCATIONCHANGE,
            hmodWinEventProc: IntPtr.Zero,
            lpfnWinEventProc: _callback,
            idProcess:       0,
            idThread:        0,
            dwFlags:         Win32WindowManager.WINEVENT_OUTOFCONTEXT
                            | Win32WindowManager.WINEVENT_SKIPOWNPROCESS);

        if (_locationHook == IntPtr.Zero)
        {
            // Rollback parcial para no dejar hooks huérfanos.
            Win32WindowManager.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
            throw new InvalidOperationException(
                "No se pudo registrar el hook EVENT_OBJECT_LOCATIONCHANGE.");
        }

        _started = true;
    }

    /// <summary>
    /// Desregistra todos los hooks. Llamado automáticamente por
    /// <see cref="Dispose"/>. Es seguro invocarlo varias veces.
    /// </summary>
    public void Stop()
    {
        if (_foregroundHook != IntPtr.Zero)
        {
            Win32WindowManager.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }

        if (_locationHook != IntPtr.Zero)
        {
            Win32WindowManager.UnhookWinEvent(_locationHook);
            _locationHook = IntPtr.Zero;
        }

        _started = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Stop();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    ~WindowMonitorService()
    {
        // Red de seguridad si el consumidor olvida Dispose: aún liberamos
        // los handles nativos para evitar fugas en el SO.
        if (_foregroundHook != IntPtr.Zero)
            Win32WindowManager.UnhookWinEvent(_foregroundHook);

        if (_locationHook != IntPtr.Zero)
            Win32WindowManager.UnhookWinEvent(_locationHook);
    }

    // ----------------------------------------------------------------
    //  Callback nativo
    // ----------------------------------------------------------------

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint   eventType,
        IntPtr hwnd,
        int    idObject,
        int    idChild,
        uint   dwEventThread,
        uint   dwmsEventTime)
    {
        // Filtramos eventos que no corresponden a la ventana en sí
        // (controles internos como scrollbars o caret generan ruido).
        if (idObject != Win32WindowManager.OBJID_WINDOW ||
            idChild  != Win32WindowManager.CHILDID_SELF)
            return;

        if (hwnd == IntPtr.Zero)
            return;

        try
        {
            string? processName = Win32WindowManager.TryGetProcessNameFromHWnd(hwnd);
            if (string.IsNullOrEmpty(processName))
                return;

            Win32WindowManager.TryGetWindowRect(hwnd, out var rect);
            string title = Win32WindowManager.TryGetWindowTitle(hwnd);

            var evt = new WindowEvent(
                Hwnd:          hwnd,
                ProcessName:   processName,
                WindowTitle:   title,
                Bounds:        rect,
                EventType:     eventType,
                CapturedAtUtc: DateTime.UtcNow);

            switch (eventType)
            {
                case Win32WindowManager.EVENT_SYSTEM_FOREGROUND:
                    ForegroundChanged?.Invoke(this, evt);
                    break;

                case Win32WindowManager.EVENT_OBJECT_LOCATIONCHANGE:
                    LocationChanged?.Invoke(this, evt);
                    break;
            }
        }
        catch (Exception ex)
        {
            // Una excepción que escape de la callback nativa puede tirar
            // el bucle de mensajes. Contenemos y notificamos.
            Debug.WriteLine($"[WindowMonitorService] {ex}");
            InternalError?.Invoke(this, ex);
        }
    }
}
