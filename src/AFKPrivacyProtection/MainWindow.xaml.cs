using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AFKPrivacyProtection.Services;
using AFKPrivacyProtection.Views;
using Application      = System.Windows.Application;
using KeyEventArgs     = System.Windows.Input.KeyEventArgs;
using MessageBox       = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage  = System.Windows.MessageBoxImage;

namespace AFKPrivacyProtection;

public partial class MainWindow : Window
{
    private const int MaxLogEntries = 500;

    private readonly WindowMonitorService _monitor      = new();
    private readonly ProcessBlacklist     _blacklist    = new();
    private readonly SecurityService      _security     = new();
    private readonly AfkStateMachine      _stateMachine;
    private readonly OverlayCoordinator   _coordinator;
    private readonly InactivityMonitor    _inactivity   = new();
    private readonly HotkeyService        _hotkey       = new();
    private readonly AppConfigRepository  _configRepo   = new();
    private readonly TrayService          _tray         = new();
    private readonly FileLogger           _fileLogger   = new();
    private readonly UpdateService        _updateSvc    = new();

    /// <summary>
    /// Guard para evitar recursión cuando ajustamos el ToggleButton
    /// programáticamente al reflejar cambios del state machine.
    /// </summary>
    private bool _suppressToggle;

    /// <summary>Suprime saves durante la carga inicial de config.</summary>
    private bool _suppressPersist = true;

    /// <summary>Marca que el usuario pidió Salir explícitamente.</summary>
    private bool _exitRequested;

    public MainWindow()
    {
        try
        {
            InitializeComponent();

            _stateMachine = new AfkStateMachine(_security);
            _coordinator  = new OverlayCoordinator(_monitor, _blacklist, _stateMachine);

            Loaded  += OnLoaded;
            Closing += OnClosingMinimizeToTray;
            Closed  += OnClosed;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"MainWindow ctor failed:\n\n{ex}",
                "AFK Privacy Protection — Init Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            throw;
        }
    }

    // ----------------------------------------------------------------
    //  Ciclo de vida
    // ----------------------------------------------------------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Wiring de logs:
        //   • FG / LC son altamente repetitivos (drags, scrolls) → Diagnostic (solo archivo)
        //   • COORD, ERR, BL son significativos → UserVisible
        _monitor.ForegroundChanged += (_, ev) => Log(LogCategory.Diagnostic, $"[FG]    {ev.ProcessName,-30} → \"{Trunc(ev.WindowTitle, 50)}\"  {ev.Bounds}");
        _monitor.LocationChanged   += (_, ev) => Log(LogCategory.Diagnostic, $"[LC]    {ev.ProcessName,-30}    {ev.Bounds}");
        _monitor.InternalError     += (_, ex) => Log($"[ERR]   {ex.Message}");
        _coordinator.Diagnostics   += (_, m)  => Log($"[COORD] {m}");
        _blacklist.Changed         += OnBlacklistChanged;

        // Hint inicial al usuario sobre dónde está el log file.
        Log($"[OK]    Log completo: {_fileLogger.LogFilePath}");

        _stateMachine.StateChanged   += OnStateMachineChanged;
        _inactivity.ThresholdReached += OnInactivityReached;
        _inactivity.ProgressTick     += OnInactivityTick;
        _hotkey.HotkeyTriggered      += OnHotkeyPressed;

        // Tray
        _tray.ToggleRequested        += OnTrayToggleRequested;
        _tray.ShowConsoleRequested   += OnTrayShowConsoleRequested;
        _tray.ExitRequested          += OnTrayExitRequested;
        _tray.CheckUpdatesRequested  += OnTrayCheckUpdatesRequested;

        // Update service
        _updateSvc.StateChanged    += OnUpdateStateChanged;

        // ---- Cargar configuración persistente ----
        var cfg = _configRepo.Load();
        Log($"[CFG]   Config cargado desde {_configRepo.ConfigFilePath} (firstRun={cfg.IsFirstRun}).");

        // Aplicar config a UI. _suppressPersist evita que las
        // asignaciones disparen Save en cadena durante carga.
        _suppressPersist = true;

        // Blacklist
        foreach (var p in cfg.Blacklist) _blacklist.Add(p);
        if (cfg.IsFirstRun && cfg.Blacklist.Count == 0)
            _blacklist.Add("notepad.exe");  // seed de demo solo en primer arranque
        RefreshBlacklistView();

        // Inactividad — UI
        InactivityEnabled.IsChecked = cfg.InactivityEnabled;
        int minutes = Math.Clamp(cfg.InactivityMinutes, (int)InactivitySlider.Minimum, (int)InactivitySlider.Maximum);
        InactivitySlider.Value = minutes;
        InactivityValueText.Text = $"{minutes} min";

        _suppressPersist = false;

        // PIN
        RefreshPinStatusLabel();

        try
        {
            _monitor.Start();
            Log("[OK]    WindowMonitorService activo.");
        }
        catch (Exception ex)
        {
            Log($"[FATAL] {ex.Message}");
        }

        // Hotkey global
        try
        {
            _hotkey.Register(this, HotkeyService.DefaultLockHotkey);
            Log($"[OK]    Hotkey registrado: {HotkeyService.DefaultLockHotkey.DisplayName}");
        }
        catch (InvalidOperationException ex)
        {
            Log($"[WARN]  {ex.Message}");
            HotkeyLabel.Text = "(no disponible)";
            HotkeyLabel.Foreground = System.Windows.Media.Brushes.IndianRed;
        }

        // Sincronizar estado del tray con la state machine.
        _tray.SetState(_stateMachine.State);

        ApplyInactivitySettings();

        // Modo silencioso (autostart): la ventana ya fue mostrada por WPF
        // (StartupUri), la ocultamos inmediatamente. El tray permanece y
        // el hotkey funciona porque el hwnd nativo de MainWindow sigue vivo.
        if (App.StartSilent)
        {
            Hide();
            Log("[OK]    Iniciado en modo silencioso (tray-only).");
        }

        // Update check al startup (background, fire-and-forget).
        // Si la app no fue instalada vía Velopack (dev local, portable zip),
        // UpdateService devuelve NotInstalledViaVelopack y no hace nada.
        _ = _updateSvc.CheckAndDownloadAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _tray.Dispose();
        _hotkey.Dispose();
        _inactivity.Dispose();
        _coordinator.Dispose();
        _monitor.Dispose();
        _fileLogger.Dispose();
    }

    // ----------------------------------------------------------------
    //  Cierre / minimize-to-tray / salida explícita
    // ----------------------------------------------------------------

    /// <summary>
    /// Comportamiento del botón X: si el usuario no pidió Salir
    /// explícitamente vía tray, sólo ocultamos la ventana. La app sigue
    /// viva en background para mantener hotkey, monitor y state machine.
    /// </summary>
    private void OnClosingMinimizeToTray(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested) return;     // shutdown real → dejamos cerrar
        e.Cancel = true;
        Hide();
        Log("[TRAY]  Ventana minimizada. App sigue activa en bandeja.");
    }

    /// <summary>
    /// Ejecuta el shutdown real. Si estamos en Protected, pide PIN
    /// primero. El usuario lo invoca desde el menú "Salir" del tray.
    /// </summary>
    private void RequestApplicationExit()
    {
        if (_stateMachine.State == AfkState.Protected)
        {
            var dlg = new PinDialog(_security, PinDialogMode.Unlock, IsVisible ? this : null);
            if (dlg.ShowDialog() != true)
                return; // cancela / PIN inválido → seguimos vivos

            _stateMachine.TryExitProtected(dlg.AcceptedPin, TransitionTrigger.PinUnlock);
        }

        _exitRequested = true;
        Close();                          // ahora OnClosing no cancela
        Application.Current.Shutdown(0);
    }

    // ----------------------------------------------------------------
    //  Toggle de protección — orquestado vía state machine + PIN
    // ----------------------------------------------------------------

    private void OnProtectionChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;

        // Primer arranque: si no hay PIN configurado, abrimos setup
        // antes de entrar en estado Protected.
        if (!_security.HasPin())
        {
            var dlg = new PinDialog(_security, PinDialogMode.Setup, this);
            if (dlg.ShowDialog() != true)
            {
                // Usuario canceló → revertimos el toggle.
                RevertToggleTo(false);
                Log("[SEC]   Setup de PIN cancelado. Protección no activada.");
                return;
            }
            RefreshPinStatusLabel();
            Log("[SEC]   PIN configurado.");
        }

        _stateMachine.TryEnterProtected(TransitionTrigger.Manual);
    }

    private void OnProtectionUnchecked(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;

        // Para desactivar exigimos PIN modal.
        var dlg = new PinDialog(_security, PinDialogMode.Unlock, this);
        if (dlg.ShowDialog() == true)
        {
            _stateMachine.TryExitProtected(dlg.AcceptedPin, TransitionTrigger.Manual);
        }
        else
        {
            // Usuario canceló o cerró el modal → volvemos a Protected.
            RevertToggleTo(true);
            Log("[SEC]   Unlock cancelado. Protección sigue activa.");
        }
    }

    /// <summary>
    /// Refleja un cambio del state machine en el ToggleButton sin
    /// disparar de vuelta los handlers Checked/Unchecked.
    /// </summary>
    private void RevertToggleTo(bool isChecked)
    {
        _suppressToggle = true;
        ProtectionToggle.IsChecked = isChecked;
        _suppressToggle = false;
    }

    private void OnStateMachineChanged(object? sender, StateTransition t)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<object?, StateTransition>(OnStateMachineChanged), sender, t);
            return;
        }

        Log($"[STATE] → {t.NewState} (trigger: {t.Trigger})");

        if (t.NewState == AfkState.Protected)
        {
            RevertToggleTo(true);
            ProtectionToggle.Content = "Desactivar Protección AFK";
            StatusText.Text           = "PROTEGIDO";
            StatusText.Foreground     = System.Windows.Media.Brushes.ForestGreen;
            _inactivity.Stop();  // mientras está armado no necesitamos polling
            SetSettingsLocked(true);
        }
        else
        {
            RevertToggleTo(false);
            ProtectionToggle.Content = "Activar Protección AFK";
            StatusText.Text           = "Normal";
            StatusText.Foreground     = System.Windows.Media.Brushes.Gray;
            ApplyInactivitySettings();  // re-arma inactividad al volver a Normal
            SetSettingsLocked(false);
        }

        // Reflejar en tray (icono + tooltip + texto del menú).
        _tray.SetState(t.NewState);
    }

    /// <summary>
    /// Bloquea o desbloquea TODOS los controles de configuración mientras
    /// el sistema está Protected. Sin esta protección habría un bypass
    /// trivial: un atacante remoto vaciaría la blacklist desde la consola
    /// y los overlays se caerían sin necesidad de PIN.
    ///
    /// El único control que permanece interactivo en estado Protected es
    /// el <c>ProtectionToggle</c>, porque su Unchecked dispara el modal
    /// de PIN — es decir, la vía LEGÍTIMA de salida.
    /// </summary>
    private void SetSettingsLocked(bool locked)
    {
        bool enabled = !locked;

        // Inactividad
        if (InactivityEnabled  is not null) InactivityEnabled.IsEnabled  = enabled;
        if (InactivitySlider   is not null) InactivitySlider.IsEnabled   = enabled;

        // PIN (la lógica interna ya exige PIN actual, pero por UX
        // deshabilitamos también el botón para señalar el bloqueo).
        if (ChangePinButton is not null) ChangePinButton.IsEnabled = enabled;

        // Blacklist — el bypass real reportado por el usuario
        if (NewProcessText        is not null) NewProcessText.IsEnabled        = enabled;
        if (AddBlacklistButton    is not null) AddBlacklistButton.IsEnabled    = enabled;
        if (RemoveBlacklistButton is not null) RemoveBlacklistButton.IsEnabled = enabled;
        if (BlacklistView         is not null) BlacklistView.IsEnabled         = enabled;
    }

    // ----------------------------------------------------------------
    //  Tray
    // ----------------------------------------------------------------

    private void OnTrayToggleRequested(object? sender, EventArgs e)
    {
        // El tray dispara el toggle programáticamente: invertimos el
        // estado actual del state machine pasando por el mismo flujo
        // que el toggle de la MainWindow (incluido el PIN si toca).
        if (_stateMachine.State == AfkState.Protected)
        {
            // Mostrar la ventana antes del modal para que el usuario
            // tenga contexto visual sobre dónde aparece el dialog.
            ShowAndFocusConsole();
            OnProtectionUnchecked(this, new RoutedEventArgs());
        }
        else
        {
            // Si no hay PIN configurado, traemos la ventana al frente
            // antes del modal de setup.
            if (!_security.HasPin()) ShowAndFocusConsole();
            OnProtectionChecked(this, new RoutedEventArgs());
        }
    }

    private void OnTrayShowConsoleRequested(object? sender, EventArgs e) => ShowAndFocusConsole();

    private void OnTrayExitRequested(object? sender, EventArgs e)
    {
        // Si estamos en Protected, el modal necesita un owner visible.
        if (_stateMachine.State == AfkState.Protected && !IsVisible)
            ShowAndFocusConsole();

        RequestApplicationExit();
    }

    private void ShowAndFocusConsole()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;   // toggle para forzar al front sin quedarnos topmost
    }

    // ----------------------------------------------------------------
    //  Persistencia
    // ----------------------------------------------------------------

    private void OnBlacklistChanged(object? sender, EventArgs e)
    {
        RefreshBlacklistView();
        PersistConfig();
    }

    private void PersistConfig()
    {
        if (_suppressPersist) return;

        try
        {
            var cfg = new AppConfig
            {
                Blacklist         = _blacklist.Snapshot().ToList(),
                InactivityEnabled = InactivityEnabled?.IsChecked == true,
                InactivityMinutes = InactivitySlider is null ? 5 : (int)InactivitySlider.Value,
            };
            _configRepo.Save(cfg);
        }
        catch (Exception ex)
        {
            Log($"[CFG]   No se pudo guardar config: {ex.Message}");
        }
    }

    // ----------------------------------------------------------------
    //  Triggers automáticos
    // ----------------------------------------------------------------

    private void OnInactivityReached(object? sender, EventArgs e)
    {
        Log($"[STATE] Inactividad de {InactivitySlider.Value} min alcanzada. Armando.");
        _stateMachine.TryEnterProtected(TransitionTrigger.Inactivity);
    }

    // Ticks de inactividad: 100% diagnóstico, no aparece en UI.
    // El archivo de log igual los recibe para troubleshooting.
    private void OnInactivityTick(object? sender, (int idleSeconds, int thresholdSeconds) e)
    {
        Log(LogCategory.Diagnostic, $"[INACT] idle={e.idleSeconds}s / threshold={e.thresholdSeconds}s");
    }

    private void OnHotkeyPressed(object? sender, EventArgs e)
    {
        Log($"[STATE] Hotkey {HotkeyService.DefaultLockHotkey.DisplayName} pulsado.");
        // El hotkey solo ARMA. Para desarmar exigimos PIN.
        _stateMachine.TryEnterProtected(TransitionTrigger.Hotkey);
    }

    // ----------------------------------------------------------------
    //  Inactividad — UI
    // ----------------------------------------------------------------

    private void OnInactivityToggled(object sender, RoutedEventArgs e)
    {
        ApplyInactivitySettings();
        PersistConfig();
    }

    private void OnInactivityChanged(object sender, System.Windows.RoutedPropertyChangedEventArgs<double> e)
    {
        if (InactivityValueText is null) return;
        InactivityValueText.Text = $"{(int)e.NewValue} min";
        ApplyInactivitySettings();
        PersistConfig();
    }

    private void ApplyInactivitySettings()
    {
        // Guarda contra eventos disparados durante InitializeComponent,
        // antes de que el ctor inicialice _stateMachine y antes de que
        // los controles XAML posteriores estén parseados. WPF dispara
        // Checked/ValueChanged en cuanto procesa los atributos, no al
        // final de la construcción de la ventana.
        if (_stateMachine is null) return;
        if (InactivityEnabled is null || InactivitySlider is null) return;

        // Solo arma el monitor cuando NO estamos ya en Protected.
        if (_stateMachine.State == AfkState.Protected)
        {
            _inactivity.Stop();
            return;
        }

        if (InactivityEnabled.IsChecked == true)
        {
            var threshold = TimeSpan.FromMinutes(InactivitySlider.Value);
            _inactivity.Start(threshold);
        }
        else
        {
            _inactivity.Stop();
        }
    }

    // ----------------------------------------------------------------
    //  Gestión de PIN
    // ----------------------------------------------------------------

    private void OnChangePinClicked(object sender, RoutedEventArgs e)
    {
        if (IsSettingsLockedByState()) return;

        // Si ya hay un PIN, exigimos el actual antes de permitir cambiar.
        if (_security.HasPin())
        {
            var verify = new PinDialog(_security, PinDialogMode.Unlock, this);
            if (verify.ShowDialog() != true)
                return;
        }

        var setup = new PinDialog(_security, PinDialogMode.Setup, this);
        if (setup.ShowDialog() == true)
        {
            RefreshPinStatusLabel();
            Log("[SEC]   PIN actualizado.");
        }
    }

    private void RefreshPinStatusLabel()
    {
        if (_security.HasPin())
        {
            PinStatusLabel.Text       = "Configurado";
            PinStatusLabel.Foreground = System.Windows.Media.Brushes.ForestGreen;
            FirstRunHint.Visibility   = Visibility.Collapsed;
        }
        else
        {
            PinStatusLabel.Text       = "No configurado";
            PinStatusLabel.Foreground = System.Windows.Media.Brushes.IndianRed;
            FirstRunHint.Visibility   = Visibility.Visible;
        }
    }

    // ----------------------------------------------------------------
    //  Blacklist (sin cambios desde Fase 2)
    // ----------------------------------------------------------------

    private void OnAddClicked(object sender, RoutedEventArgs e)
    {
        if (IsSettingsLockedByState()) return;
        CommitNewProcess();
    }

    private void OnNewProcessKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (IsSettingsLockedByState()) return;
            CommitNewProcess();
        }
    }

    private void CommitNewProcess()
    {
        string name = NewProcessText.Text;
        if (string.IsNullOrWhiteSpace(name)) return;

        if (_blacklist.Add(name))
            Log($"[BL]    + {name.Trim().ToLowerInvariant()}");

        NewProcessText.Clear();
        NewProcessText.Focus();
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (IsSettingsLockedByState()) return;
        if (BlacklistView.SelectedItem is string selected && _blacklist.Remove(selected))
            Log($"[BL]    – {selected}");
    }

    /// <summary>
    /// Guard de defensa en profundidad: rechaza mutaciones de
    /// configuración si el state machine está en Protected. Cubre
    /// cualquier camino que invoque el handler sin pasar por el
    /// IsEnabled de la UI (ej. atajos de teclado, automation).
    /// </summary>
    private bool IsSettingsLockedByState()
    {
        if (_stateMachine.State == AfkState.Protected)
        {
            Log("[SEC]   Intento de modificar configuración mientras está PROTECTED. Bloqueado.");
            return true;
        }
        return false;
    }

    private void RefreshBlacklistView()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshBlacklistView));
            return;
        }

        BlacklistView.Items.Clear();
        foreach (var p in _blacklist.Snapshot())
            BlacklistView.Items.Add(p);
    }

    // ----------------------------------------------------------------
    //  Log
    // ----------------------------------------------------------------

    /// <summary>
    /// Punto único de entrada para emitir un evento. Lo más útil del
    /// refactor productivo: separa lo que debe ver el usuario final
    /// (UserVisible) de la telemetría detallada para soporte (Diagnostic).
    /// El archivo de log siempre recibe todo, la UI solo lo significativo.
    /// </summary>
    private void Log(LogCategory category, string line)
    {
        // Persistencia siempre (cualquier hilo, FileLogger es thread-safe).
        _fileLogger.Write(category, line);

        if (category != LogCategory.UserVisible)
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<LogCategory, string>(Log), category, line);
            return;
        }

        EventLog.Items.Insert(0, $"{DateTime.Now:HH:mm:ss.fff}  {line}");
        while (EventLog.Items.Count > MaxLogEntries)
            EventLog.Items.RemoveAt(EventLog.Items.Count - 1);
    }

    /// <summary>Sobrecarga de conveniencia: <c>UserVisible</c> por defecto.</summary>
    private void Log(string line) => Log(LogCategory.UserVisible, line);

    private void OnAboutClicked(object sender, RoutedEventArgs e)
    {
        var dlg = new AboutDialog(_fileLogger.LogFilePath, this);
        dlg.ShowDialog();
    }

    // ----------------------------------------------------------------
    //  Update flow (Velopack)
    // ----------------------------------------------------------------

    private void OnUpdateStateChanged(object? sender, UpdateState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<object?, UpdateState>(OnUpdateStateChanged), sender, state);
            return;
        }

        switch (state)
        {
            case UpdateState.Checking:
                Log("[UPD]   Buscando actualizaciones...");
                break;

            case UpdateState.Downloading:
                Log($"[UPD]   Versión {_updateSvc.Available?.Version} encontrada. Descargando en background...");
                UpdateBannerText.Text = $"Descargando versión {_updateSvc.Available?.Version}...";
                UpdateBanner.Visibility = Visibility.Visible;
                ApplyUpdateButton.IsEnabled = false;
                break;

            case UpdateState.ReadyToApply:
                Log($"[UPD]   Versión {_updateSvc.Available?.Version} lista para aplicar.");
                UpdateBannerText.Text = $"Versión {_updateSvc.Available?.Version} lista. Reiniciá para aplicarla.";
                UpdateBanner.Visibility = Visibility.Visible;
                ApplyUpdateButton.IsEnabled = true;
                break;

            case UpdateState.UpToDate:
                Log("[UPD]   Versión instalada es la más reciente.");
                UpdateBanner.Visibility = Visibility.Collapsed;
                break;

            case UpdateState.NotInstalledViaVelopack:
                Log("[UPD]   No se puede actualizar: la app no fue instalada vía Velopack (dev o portable).");
                UpdateBanner.Visibility = Visibility.Collapsed;
                break;

            case UpdateState.Error:
                Log($"[UPD]   Error al verificar actualizaciones: {_updateSvc.LastError}");
                UpdateBanner.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void OnApplyUpdateClicked(object sender, RoutedEventArgs e)
    {
        Log("[UPD]   Aplicando actualización y reiniciando...");
        _updateSvc.ApplyAndRestart();
    }

    private void OnTrayCheckUpdatesRequested(object? sender, EventArgs e)
    {
        // Llamada manual: si ya hay una verificación en curso, no la
        // duplicamos. El UpdateService internamente serializa.
        _ = _updateSvc.CheckAndDownloadAsync();
    }

    private static string Trunc(string s, int max)
        => string.IsNullOrEmpty(s) ? string.Empty
         : s.Length <= max         ? s
         : s[..max] + "…";
}
