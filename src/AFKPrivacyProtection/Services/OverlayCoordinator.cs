using System.Windows;
using System.Windows.Threading;
using AFKPrivacyProtection.Interop;
using AFKPrivacyProtection.Views;
using Application = System.Windows.Application;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Coordinador central de Fase 2.
///
/// Subscribe los eventos de <see cref="WindowMonitorService"/> y mantiene
/// un overlay activo por cada HWND objetivo cuyo proceso esté en la
/// <see cref="ProcessBlacklist"/>, siempre y cuando la protección esté
/// activa (<see cref="IsProtectionEnabled"/>).
///
/// Diseño:
///   • Diccionario hwnd → overlay (one-to-one).
///   • Reposicionamiento en O(1) por evento de LOCATIONCHANGE.
///   • Limpieza perezosa: cada FOREGROUND y cada LOCATIONCHANGE valida
///     que los handles cacheados sigan vivos y purga overlays huérfanos.
///   • Timer redundante de baja prioridad (1 Hz) que reafirma TOPMOST y
///     destruye overlays cuyo objetivo desapareció sin avisar. Esto cubre
///     procesos que se cierran sin generar más eventos.
///
/// Threading:
///   • Toda operación se enruta al hilo de UI (Dispatcher). Los hooks
///     entregan eventos ya en ese hilo, pero el timer y la activación
///     manual también deben pasar por el Dispatcher para crear ventanas.
/// </summary>
public sealed class OverlayCoordinator : IDisposable
{
    private readonly Dispatcher           _ui;
    private readonly WindowMonitorService _monitor;
    private readonly ProcessBlacklist     _blacklist;
    private readonly AfkStateMachine      _stateMachine;
    private readonly Dictionary<IntPtr, GuardianOverlayView> _overlays = new();
    private readonly Dictionary<IntPtr, IntPtr> _lastKnownMonitor = new();
    private readonly DispatcherTimer      _sweepTimer;

    private bool _enabled;
    private bool _disposed;

    /// <summary>Emite mensajes de diagnóstico legibles para la UI.</summary>
    public event EventHandler<string>? Diagnostics;

    public OverlayCoordinator(
        WindowMonitorService monitor,
        ProcessBlacklist     blacklist,
        AfkStateMachine      stateMachine)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(blacklist);
        ArgumentNullException.ThrowIfNull(stateMachine);

        _ui           = Application.Current.Dispatcher;
        _monitor      = monitor;
        _blacklist    = blacklist;
        _stateMachine = stateMachine;

        _monitor.ForegroundChanged   += OnForegroundChanged;
        _monitor.LocationChanged     += OnLocationChanged;
        _stateMachine.StateChanged   += OnStateChanged;

        // Fase 5: sweep cada 500ms. La frecuencia más alta sirve para:
        //   • Reasentar HWND_TOPMOST contra apps elevadas que se cuelan
        //     por encima (Task Manager con "Always on top", popups UAC).
        //   • Detectar más rápido procesos protegidos que el flujo normal
        //     de eventos se perdió (race conditions al abrir múltiples).
        _sweepTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _sweepTimer.Tick += OnSweep;
    }

    public bool IsProtectionEnabled => _enabled;

    // ----------------------------------------------------------------
    //  Reacción al state machine
    // ----------------------------------------------------------------

    private void OnStateChanged(object? sender, StateTransition t)
    {
        // El state machine puede disparar desde cualquier hilo; nos
        // marshallamos al UI para tocar overlays y timer.
        if (!_ui.CheckAccess())
        {
            _ui.BeginInvoke(new Action(() => OnStateChanged(sender, t)));
            return;
        }

        if (t.NewState == AfkState.Protected) Activate(t.Trigger);
        else                                  Deactivate(t.Trigger);
    }

    private void Activate(TransitionTrigger trigger)
    {
        if (_disposed || _enabled) return;
        _enabled = true;
        _sweepTimer.Start();
        Emit($"Protección ACTIVADA (trigger: {trigger}). Aplicando overlays.");
        EvaluateForegroundNow();
    }

    private void Deactivate(TransitionTrigger trigger)
    {
        if (_disposed || !_enabled) return;
        _enabled = false;
        _sweepTimer.Stop();
        TearDownAllOverlays();
        Emit($"Protección DESACTIVADA (trigger: {trigger}). Overlays liberados.");
    }

    // ----------------------------------------------------------------
    //  Handlers de eventos del monitor
    // ----------------------------------------------------------------

    private void OnForegroundChanged(object? sender, WindowEvent e)
    {
        if (!_enabled) return;
        _ui.BeginInvoke(new Action(() => HandleForegroundChange(e)));
    }

    private void OnLocationChanged(object? sender, WindowEvent e)
    {
        if (!_enabled) return;
        // Filtro temprano: solo procesamos LC si el hwnd corresponde a un
        // overlay vivo. Evita despachar trabajo al UI para eventos de
        // ventanas que nunca nos interesarán.
        if (!_overlays.ContainsKey(e.Hwnd)) return;
        _ui.BeginInvoke(new Action(() => HandleLocationChange(e)));
    }

    /// <summary>
    /// Cambio de foreground en el sistema. Implementa el modelo de
    /// "overlay anclado al foreground del target": solo se muestra
    /// cuando su ventana objetivo está activa; en cuanto el usuario
    /// pasa a otra app (juego, navegador), todos los overlays se
    /// ocultan para no superponerse sobre contenido no protegido.
    /// </summary>
    private void HandleForegroundChange(WindowEvent e)
    {
        // Defensa: si el nuevo foreground es uno de NUESTROS overlays
        // (debería estar filtrado por SKIPOWNPROCESS, pero por seguridad),
        // ignorar el evento — el overlay ya está donde debe estar.
        if (IsOurOverlayHwnd(e.Hwnd))
            return;

        // ANTI Win+D / Win+M / Show-Desktop:
        // Si el shell (Progman/WorkerW) acaba de tomar foreground mientras
        // estamos Protected, significa que el usuario remoto minimizó todo.
        // Restauramos cada hwnd protegido para revertir el bypass.
        if (Win32WindowManager.IsDesktopWindow(e.Hwnd))
        {
            HandleDesktopShown();
            return;
        }

        // 1) Ocultar TODO overlay cuyo target ya no es el foreground.
        //    Esto cubre el caso del usuario que regresa al juego.
        foreach (var (hwnd, overlay) in _overlays)
        {
            if (hwnd != e.Hwnd)
                overlay.HideOverlay();
        }

        // 2) Procesar el nuevo foreground: si es protegido, asegurar
        //    overlay visible + reclamar foco.
        ApplyOrUpdate(e);
    }

    /// <summary>
    /// Reacciona ante "Show Desktop" (Win+D, Win+M, click en botón del taskbar).
    /// Si estamos en Protected, restaura cada hwnd rastreado — efectivamente
    /// vetando el bypass. Si no estamos protegidos, no interferimos con el
    /// uso legítimo del shortcut.
    /// </summary>
    private void HandleDesktopShown()
    {
        if (!_enabled) return;

        Emit("Detectado Show-Desktop (Win+D/Win+M). Restaurando ventanas protegidas.");

        foreach (var (hwnd, _) in _overlays)
        {
            if (Win32WindowManager.IsWindow(hwnd))
            {
                Win32WindowManager.ShowWindow(hwnd, Win32WindowManager.SW_SHOWNOACTIVATE);
                // Forzamos al frente para disparar el flujo normal de
                // FOREGROUND → ApplyOrUpdate que recolocará el overlay.
                Win32WindowManager.ForceForegroundWindow(hwnd);
            }
        }
    }

    /// <summary>
    /// LOCATIONCHANGE solo es relevante si el target del overlay sigue
    /// siendo el foreground. Si el usuario movió la ventana protegida
    /// programáticamente mientras está en segundo plano, no la mostramos.
    /// </summary>
    private void HandleLocationChange(WindowEvent e)
    {
        if (!_overlays.TryGetValue(e.Hwnd, out var overlay))
            return;

        if (!IsOverlayActive(overlay, e.Hwnd))
        {
            overlay.HideOverlay();
            return;
        }

        ApplyOrUpdate(e);
    }

    /// <summary>
    /// Un overlay se considera "activo" cuando el foreground del sistema
    /// es bien el target protegido, bien el propio overlay (caso normal
    /// tras ClaimForeground). Esta unificación es CRÍTICA: sin ella, los
    /// chequeos de visibilidad esconden el overlay cada vez que el propio
    /// overlay tiene el foco, provocando un blink infinito a 60 Hz por
    /// cada LOCATIONCHANGE del target.
    /// </summary>
    private static bool IsOverlayActive(GuardianOverlayView overlay, IntPtr targetHwnd)
    {
        IntPtr fg = Win32WindowManager.GetForegroundWindow();
        return fg == targetHwnd || fg == overlay.OverlayHwnd;
    }

    // ----------------------------------------------------------------
    //  Lógica de aplicación
    // ----------------------------------------------------------------

    private void ApplyOrUpdate(WindowEvent e)
    {
        // Filtro: ¿el proceso está en la blacklist?
        if (!_blacklist.Contains(e.ProcessName))
        {
            // El proceso NO está protegido, pero podría haber un overlay
            // residual sobre el mismo hwnd si la blacklist cambió en vivo.
            if (_overlays.ContainsKey(e.Hwnd))
                DestroyOverlay(e.Hwnd);
            return;
        }

        // Defensa: nunca crear un overlay sobre uno de nuestros propios overlays.
        if (_overlays.ContainsKey(e.Hwnd) == false &&
            IsOurOverlayHwnd(e.Hwnd))
            return;

        // Filtro: ventana oculta o minimizada → ocultar el overlay existente.
        if (Win32WindowManager.IsHiddenOrMinimized(e.Hwnd))
        {
            if (_overlays.TryGetValue(e.Hwnd, out var existing))
                existing.HideOverlay();
            return;
        }

        bool justCreated = false;
        if (!_overlays.TryGetValue(e.Hwnd, out var overlay))
        {
            overlay = new GuardianOverlayView(e.Hwnd, e.ProcessName);
            overlay.PinSubmitted += OnOverlayPinSubmitted;
            _overlays[e.Hwnd] = overlay;
            overlay.Show();
            justCreated = true;
            Emit($"Overlay creado para {e.ProcessName} (hwnd=0x{e.Hwnd.ToInt64():X}).");
        }

        TrackMonitorTransition(e.Hwnd, e.ProcessName);
        overlay.UpdateBounds(e.Bounds);

        // Reclamamos foreground solo cuando el evento es FOREGROUND o
        // cuando acabamos de crear el overlay. Evitamos hacerlo en cada
        // LOCATIONCHANGE para no provocar parpadeo durante drags ni
        // saturar el SO con cambios de cola de entrada.
        if (justCreated || e.EventType == Win32WindowManager.EVENT_SYSTEM_FOREGROUND)
            overlay.ClaimForeground();
    }

    private bool IsOurOverlayHwnd(IntPtr hwnd)
    {
        foreach (var ov in _overlays.Values)
        {
            if (new System.Windows.Interop.WindowInteropHelper(ov).Handle == hwnd)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Detecta cuando el target cruza entre monitores y emite un log
    /// diagnóstico con el DPI del nuevo monitor. Crucial para verificar
    /// que la composición se mantiene al pixel en setups 4K@200% +
    /// 1080p@100%. La app declara Per-Monitor V2 en el manifest, así que
    /// las coordenadas que recibimos ya son físicas — este log confirma
    /// que el sistema operativo asigna correctamente la ventana.
    /// </summary>
    private void TrackMonitorTransition(IntPtr targetHwnd, string processName)
    {
        IntPtr current = Win32WindowManager.MonitorFromWindow(
            targetHwnd, Win32WindowManager.MONITOR_DEFAULTTONEAREST);

        if (current == IntPtr.Zero) return;

        if (_lastKnownMonitor.TryGetValue(targetHwnd, out var prev) && prev == current)
            return; // mismo monitor que la última vez — no logueamos ruido

        _lastKnownMonitor[targetHwnd] = current;
        uint dpi = Win32WindowManager.GetWindowDpi(targetHwnd);
        int scalePct = (int)Math.Round(dpi * 100.0 / 96.0);
        Emit($"[DPI]   {processName} → monitor 0x{current.ToInt64():X}, DPI={dpi} ({scalePct}%).");
    }

    /// <summary>
    /// Inspección puntual: si la ventana en primer plano ya pertenece a
    /// un proceso blacklisted, aplicar inmediatamente sin esperar al
    /// próximo cambio de foco.
    /// </summary>
    private void EvaluateForegroundNow()
    {
        IntPtr fg = Win32WindowManager.GetForegroundWindow();
        if (fg == IntPtr.Zero) return;

        string? proc = Win32WindowManager.TryGetProcessNameFromHWnd(fg);
        if (proc is null) return;

        if (!Win32WindowManager.TryGetWindowRect(fg, out var rect)) return;

        ApplyOrUpdate(new WindowEvent(
            fg,
            proc,
            Win32WindowManager.TryGetWindowTitle(fg),
            rect,
            Win32WindowManager.EVENT_SYSTEM_FOREGROUND,
            DateTime.UtcNow));
    }

    // ----------------------------------------------------------------
    //  Barrido de overlays huérfanos / reafirmación de TOPMOST
    // ----------------------------------------------------------------

    private void OnSweep(object? sender, EventArgs e)
    {
        if (_disposed) return;

        List<IntPtr>? dead = null;

        foreach (var (hwnd, overlay) in _overlays)
        {
            // (a) Poda: targets cuyo handle ya no es válido.
            if (!Win32WindowManager.IsWindow(hwnd))
            {
                (dead ??= new()).Add(hwnd);
                continue;
            }

            // (b) Reafirmación de posición solo si el overlay está activo
            //     (target o el propio overlay están en foreground). Para
            //     el resto, garantizamos que permanezcan ocultos.
            if (IsOverlayActive(overlay, hwnd) &&
                !Win32WindowManager.IsHiddenOrMinimized(hwnd))
            {
                if (Win32WindowManager.TryGetWindowRect(hwnd, out var r))
                    overlay.UpdateBounds(r);
            }
            else
            {
                overlay.HideOverlay();
            }
        }

        if (dead is not null)
            foreach (var h in dead) DestroyOverlay(h);
    }

    // ----------------------------------------------------------------
    //  Limpieza
    // ----------------------------------------------------------------

    private void DestroyOverlay(IntPtr hwnd)
    {
        if (_overlays.Remove(hwnd, out var overlay))
        {
            _lastKnownMonitor.Remove(hwnd);
            overlay.PinSubmitted -= OnOverlayPinSubmitted;
            try { overlay.ForceClose(); } catch { /* defensa */ }
            Emit($"Overlay liberado (hwnd=0x{hwnd.ToInt64():X}).");
        }
    }

    /// <summary>
    /// Handler para el PIN inline del overlay. Delega la verificación
    /// al <see cref="AfkStateMachine"/> y notifica al overlay si fue
    /// rechazado (shake + mensaje). En caso de éxito, la propia
    /// transición a Normal disparará <see cref="OnStateChanged"/> que
    /// se encargará de cerrar todos los overlays.
    /// </summary>
    private void OnOverlayPinSubmitted(object? sender, string pin)
    {
        if (sender is not GuardianOverlayView overlay) return;

        var result = _stateMachine.TryExitProtected(pin, TransitionTrigger.PinUnlock);

        switch (result)
        {
            case PinVerificationResult.Ok:
                // No hacemos nada aquí: OnStateChanged → Deactivate
                // cierra todos los overlays en cadena.
                Emit("PIN correcto. Desactivando protección.");
                break;

            case PinVerificationResult.Wrong:
                overlay.NotifyPinRejected("Incorrect PIN");
                Emit("Intento de PIN inline rechazado.");
                break;

            case PinVerificationResult.LockedOut:
                // No conocemos los segundos exactos aquí; el overlay
                // simplemente muestra un mensaje genérico.
                overlay.NotifyPinRejected("Locked — too many attempts");
                Emit("PIN inline bloqueado por exceso de intentos.");
                break;
        }
    }

    private void TearDownAllOverlays()
    {
        var snapshot = _overlays.Keys.ToArray();
        foreach (var h in snapshot) DestroyOverlay(h);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _sweepTimer.Stop();
        _monitor.ForegroundChanged -= OnForegroundChanged;
        _monitor.LocationChanged   -= OnLocationChanged;
        _stateMachine.StateChanged -= OnStateChanged;

        if (_ui.CheckAccess())
            TearDownAllOverlays();
        else
            _ui.Invoke(TearDownAllOverlays);
    }

    private void Emit(string msg) => Diagnostics?.Invoke(this, msg);
}
