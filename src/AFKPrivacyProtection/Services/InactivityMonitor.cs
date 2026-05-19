using System.Runtime.InteropServices;
using System.Windows.Threading;
using AFKPrivacyProtection.Interop;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Detecta inactividad del usuario LOCAL (no del input remoto) por
/// polling de <c>GetLastInputInfo</c>.
///
/// Notas críticas:
///   • GetLastInputInfo es una API de consulta: NO instala hooks. Es
///     compatible con sistemas Anti-Cheat.
///   • Mide tiempo desde el último input LOCAL en la sesión. Un cliente
///     Moonlight remoto inyecta inputs en la misma sesión, por lo que
///     dichos inputs SÍ resetean el contador (cuando el dueño está
///     viendo en remoto, no se activa AFK por accidente).
///   • La rama AFK se activa exactamente UNA vez por ciclo; una vez
///     disparada, el monitor se detiene hasta que el caller llame a
///     <see cref="Restart"/> (típicamente cuando vuelve a Normal).
///
/// Threading: corre sobre <see cref="DispatcherTimer"/> → eventos se
/// entregan en el hilo de UI.
/// </summary>
public sealed class InactivityMonitor : IDisposable
{
    private readonly DispatcherTimer _timer;
    private TimeSpan _threshold;
    private bool     _armed;
    private bool     _disposed;

    /// <summary>Frecuencia de polling. 2 s es suficientemente fino y barato.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Se dispara al alcanzar el threshold de inactividad.</summary>
    public event EventHandler? ThresholdReached;

    /// <summary>
    /// Se dispara en cada tick del polling con el idle actual y el
    /// threshold configurado, en segundos. Útil para diagnóstico.
    /// </summary>
    public event EventHandler<(int idleSeconds, int thresholdSeconds)>? ProgressTick;

    public InactivityMonitor()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = PollInterval
        };
        _timer.Tick += OnTick;
    }

    /// <summary>Threshold actual (solo informativo).</summary>
    public TimeSpan Threshold => _threshold;

    /// <summary>
    /// Arma el monitor con el umbral indicado. Si ya estaba armado, se
    /// reconfigura sobre la marcha sin perder mediciones.
    /// </summary>
    public void Start(TimeSpan threshold)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (threshold <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(threshold));

        _threshold = threshold;
        _armed     = true;
        _timer.Start();
    }

    /// <summary>Reinicia el monitor con el threshold previo.</summary>
    public void Restart()
    {
        if (_disposed || _threshold <= TimeSpan.Zero) return;
        _armed = true;
        _timer.Start();
    }

    public void Stop()
    {
        _armed = false;
        _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_armed) return;

        try
        {
            var info = new Win32WindowManager.LASTINPUTINFO
            {
                cbSize = (uint)Marshal.SizeOf<Win32WindowManager.LASTINPUTINFO>()
            };

            if (!Win32WindowManager.GetLastInputInfo(ref info)) return;

            uint nowTick = Win32WindowManager.GetTickCount();
            uint idleMs  = unchecked(nowTick - info.dwTime);

            int idleSec      = (int)(idleMs / 1000);
            int thresholdSec = (int)_threshold.TotalSeconds;

            ProgressTick?.Invoke(this, (idleSec, thresholdSec));

            if (idleMs >= _threshold.TotalMilliseconds)
            {
                _armed = false;
                _timer.Stop();
                ThresholdReached?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception)
        {
            // Si OnTick lanza, el DispatcherTimer puede detenerse silenciosamente.
            // Capturamos para preservar el tick siguiente.
        }
    }
}
