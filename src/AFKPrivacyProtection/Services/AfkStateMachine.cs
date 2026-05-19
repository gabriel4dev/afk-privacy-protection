namespace AFKPrivacyProtection.Services;

public enum AfkState
{
    /// <summary>Monitoreo pasivo; no se aplican overlays.</summary>
    Normal,
    /// <summary>Protección activa; overlays anclados a apps blacklisted.</summary>
    Protected
}

/// <summary>
/// Razón por la cual se solicitó una transición. Permite a la UI y al
/// log diagnóstico distinguir el origen sin acoplarse al estado interno.
/// </summary>
public enum TransitionTrigger
{
    Manual,       // Toggle de MainWindow / clic explícito del usuario
    Inactivity,   // InactivityMonitor detectó el threshold
    Hotkey,       // RegisterHotKey disparó WM_HOTKEY
    PinUnlock     // PIN correcto en PinDialog o overlay inline
}

/// <summary>
/// Único punto de verdad del estado AFK del sistema.
///
/// Política de transiciones:
///   • <c>Normal → Protected</c>: libre (cualquier trigger).
///   • <c>Protected → Normal</c>: SOLO con PIN válido. La verificación
///     se delega al <see cref="SecurityService"/> inyectado.
///
/// Es un objeto sin afinidad de hilo: thread-safe internamente, pero
/// el evento <see cref="StateChanged"/> se dispara en el hilo del caller.
/// Los suscriptores que necesiten tocar UI deben marshallar al Dispatcher.
/// </summary>
public sealed class AfkStateMachine
{
    private readonly SecurityService _security;
    private readonly object          _gate = new();
    private          AfkState        _state;

    public AfkStateMachine(SecurityService security)
    {
        ArgumentNullException.ThrowIfNull(security);
        _security = security;
        _state    = AfkState.Normal;
    }

    public AfkState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>Se dispara después de cada transición efectiva.</summary>
    public event EventHandler<StateTransition>? StateChanged;

    /// <summary>
    /// Solicita entrar en estado Protected. No requiere PIN. Idempotente.
    /// </summary>
    public bool TryEnterProtected(TransitionTrigger trigger)
    {
        bool changed;
        lock (_gate)
        {
            if (_state == AfkState.Protected) return false;
            _state = AfkState.Protected;
            changed = true;
        }

        if (changed)
            StateChanged?.Invoke(this, new StateTransition(AfkState.Protected, trigger));

        return true;
    }

    /// <summary>
    /// Solicita salir del estado Protected. Requiere PIN válido. Devuelve
    /// el resultado de la verificación; solo en caso <see cref="PinVerificationResult.Ok"/>
    /// se realiza la transición.
    /// </summary>
    public PinVerificationResult TryExitProtected(string pin, TransitionTrigger trigger)
    {
        var result = _security.Verify(pin);
        if (result != PinVerificationResult.Ok)
            return result;

        bool changed;
        lock (_gate)
        {
            if (_state == AfkState.Normal) return PinVerificationResult.Ok;
            _state = AfkState.Normal;
            changed = true;
        }

        if (changed)
            StateChanged?.Invoke(this, new StateTransition(AfkState.Normal, trigger));

        return PinVerificationResult.Ok;
    }

    /// <summary>
    /// Salida forzada (sin PIN). Reservado para shutdown limpio de la app
    /// y para cuando el usuario reconfigura el PIN. NO debe exponerse a
    /// flujos de UI normales.
    /// </summary>
    internal void ForceNormal()
    {
        bool changed;
        lock (_gate)
        {
            if (_state == AfkState.Normal) return;
            _state = AfkState.Normal;
            changed = true;
        }

        if (changed)
            StateChanged?.Invoke(this, new StateTransition(AfkState.Normal, TransitionTrigger.Manual));
    }
}

public sealed record StateTransition(AfkState NewState, TransitionTrigger Trigger);
