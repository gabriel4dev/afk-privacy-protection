using System.Windows;
using System.Windows.Interop;
using AFKPrivacyProtection.Interop;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Definición de un hotkey global del sistema.
/// </summary>
/// <param name="Modifiers">
/// Combinación de banderas <c>MOD_*</c> de <see cref="Win32WindowManager"/>.
/// </param>
/// <param name="VirtualKey">Código VK (ej. <c>0x4C</c> = 'L').</param>
public sealed record HotkeyDefinition(uint Modifiers, uint VirtualKey, string DisplayName);

/// <summary>
/// Wrapper limpio sobre <c>RegisterHotKey</c> / <c>UnregisterHotKey</c>.
///
/// Diferencias vs. un keyboard hook (<c>WH_KEYBOARD_LL</c>):
///   • RegisterHotKey usa el subsistema de WM_HOTKEY del SO; el SO
///     enruta la combinación a la cola de mensajes del hwnd registrado.
///   • NO intercepta keystrokes arbitrarios → invisible para Anti-Cheat.
///   • Es global por sesión pero solo para LA combinación registrada.
///
/// Implementación:
///   • Engancha el WndProc del MainWindow vía <see cref="HwndSource.AddHook"/>.
///   • Al recibir WM_HOTKEY con el id esperado, dispara
///     <see cref="HotkeyTriggered"/> en el hilo de UI.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    // Id arbitrario pero único dentro del proceso.
    private const int HotkeyId = 0xAF00;

    private HwndSource? _source;
    private IntPtr      _hwnd;
    private bool        _registered;
    private bool        _disposed;

    public event EventHandler? HotkeyTriggered;

    /// <summary>
    /// Registra el hotkey contra el hwnd del <paramref name="hostWindow"/>.
    /// El hwnd debe existir; si la ventana no se ha mostrado todavía,
    /// se fuerza la creación con <see cref="WindowInteropHelper.EnsureHandle"/>.
    /// </summary>
    public void Register(Window hostWindow, HotkeyDefinition hotkey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(hostWindow);
        ArgumentNullException.ThrowIfNull(hotkey);

        if (_registered)
            Unregister();

        var helper = new WindowInteropHelper(hostWindow);
        _hwnd      = helper.EnsureHandle();
        _source    = HwndSource.FromHwnd(_hwnd);
        if (_source is null)
            throw new InvalidOperationException("No se pudo obtener el HwndSource del host.");

        _source.AddHook(WndProc);

        // MOD_NOREPEAT evita múltiples disparos si el usuario sostiene la tecla.
        bool ok = Win32WindowManager.RegisterHotKey(
            _hwnd, HotkeyId,
            hotkey.Modifiers | Win32WindowManager.MOD_NOREPEAT,
            hotkey.VirtualKey);

        if (!ok)
        {
            _source.RemoveHook(WndProc);
            _source = null;
            _hwnd   = IntPtr.Zero;
            throw new InvalidOperationException(
                $"No se pudo registrar el hotkey '{hotkey.DisplayName}'. " +
                "Probablemente esté ocupado por otra aplicación.");
        }

        _registered = true;
    }

    public void Unregister()
    {
        if (!_registered) return;
        Win32WindowManager.UnregisterHotKey(_hwnd, HotkeyId);
        _source?.RemoveHook(WndProc);
        _source     = null;
        _hwnd       = IntPtr.Zero;
        _registered = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32WindowManager.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            HotkeyTriggered?.Invoke(this, EventArgs.Empty);
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ================================================================
    //  Defaults útiles para la app
    // ================================================================

    /// <summary>
    /// Combinación por defecto: <c>Ctrl + Alt + L</c> (L = Lock).
    /// No colisiona con atajos comunes de Windows ni de juegos.
    /// </summary>
    public static readonly HotkeyDefinition DefaultLockHotkey = new(
        Modifiers: Win32WindowManager.MOD_CONTROL | Win32WindowManager.MOD_ALT,
        VirtualKey: 0x4C, // VK_L
        DisplayName: "Ctrl + Alt + L");
}
