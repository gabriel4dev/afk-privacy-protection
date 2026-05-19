using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFKPrivacyProtection.Interop;
using Color   = System.Windows.Media.Color;
using Brush   = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace AFKPrivacyProtection.Views;

/// <summary>
/// Ventana de máscara anclada a <see cref="TargetHwnd"/>. Adicionalmente
/// captura los <c>WM_KEYDOWN</c> vía hook nativo para implementar el
/// PIN inline. Cualquier dígito recibido se acumula y se valida al
/// alcanzar la longitud configurada.
/// </summary>
public partial class GuardianOverlayView : Window
{
    private const int PinLength = 4;

    // Virtual-Key codes para 0–9 (top row y numpad).
    private const int VK_0  = 0x30, VK_9  = 0x39;
    private const int VK_N0 = 0x60, VK_N9 = 0x69;
    private const int VK_BACK   = 0x08;
    private const int VK_ESCAPE = 0x1B;

    private IntPtr _hwnd;
    private bool   _closingAuthorized;

    private readonly StringBuilder _pinBuffer = new(PinLength);

    /// <summary>HWND del proceso protegido cuyo área cubre este overlay.</summary>
    public IntPtr TargetHwnd { get; }

    /// <summary>Nombre del ejecutable objetivo (para diagnóstico).</summary>
    public string TargetProcess { get; }

    /// <summary>HWND nativo del propio overlay (disponible tras SourceInitialized).</summary>
    public IntPtr OverlayHwnd => _hwnd;

    /// <summary>
    /// Se dispara cuando el dueño completa la entrada del PIN. El
    /// coordinador valida contra <c>SecurityService</c> y, si es
    /// correcto, transiciona el estado y cierra todos los overlays.
    /// </summary>
    public event EventHandler<string>? PinSubmitted;

    public GuardianOverlayView(IntPtr targetHwnd, string targetProcess)
    {
        InitializeComponent();
        TargetHwnd    = targetHwnd;
        TargetProcess = targetProcess;

        Width  = 1;
        Height = 1;
        Left   = -32000;
        Top    = -32000;

        SourceInitialized += OnSourceInitialized;
        Closing           += OnClosingInterceptor;
    }

    // ----------------------------------------------------------------
    //  Inicialización: estilos extendidos + hook nativo de WM_KEYDOWN
    // ----------------------------------------------------------------

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var helper = new WindowInteropHelper(this);
        _hwnd = helper.Handle;

        Win32WindowManager.AddExtendedStyle(
            _hwnd,
            Win32WindowManager.WS_EX_TOOLWINDOW);

        // Enganchamos el WndProc para recibir WM_KEYDOWN directamente.
        // No dependemos de WPF Focus / KeyDown routing — la ventana
        // sigue siendo Focusable=False a nivel WPF, pero el hwnd nativo
        // recibe las keystrokes mientras es foreground.
        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
    }

    public void ClaimForeground()
    {
        if (_hwnd == IntPtr.Zero) return;
        Win32WindowManager.ForceForegroundWindow(_hwnd);
    }

    // ----------------------------------------------------------------
    //  Posicionamiento (sin cambios desde Fase 2)
    // ----------------------------------------------------------------

    public void UpdateBounds(Win32WindowManager.RECT bounds)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        Win32WindowManager.SetWindowPos(
            _hwnd,
            Win32WindowManager.HWND_TOPMOST,
            bounds.Left, bounds.Top,
            bounds.Width, bounds.Height,
            Win32WindowManager.SWP_NOACTIVATE   |
            Win32WindowManager.SWP_NOOWNERZORDER|
            Win32WindowManager.SWP_SHOWWINDOW   |
            Win32WindowManager.SWP_ASYNCWINDOWPOS);
    }

    public void HideOverlay()
    {
        if (_hwnd == IntPtr.Zero) return;
        Win32WindowManager.ShowWindow(_hwnd, Win32WindowManager.SW_HIDE);
        // Limpiar buffer cuando el overlay se oculta — el siguiente
        // intento empieza limpio cuando el target vuelva a foreground.
        ResetPin();
    }

    // ----------------------------------------------------------------
    //  Cierre controlado
    // ----------------------------------------------------------------

    private void OnClosingInterceptor(object? sender, CancelEventArgs e)
    {
        if (!_closingAuthorized)
            e.Cancel = true;
    }

    public void ForceClose()
    {
        _closingAuthorized = true;
        Close();
    }

    // ----------------------------------------------------------------
    //  Hook WndProc: captura WM_KEYDOWN y rellena el buffer del PIN
    // ----------------------------------------------------------------

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Win32WindowManager.WM_KEYDOWN)
            return IntPtr.Zero;

        int vk = wParam.ToInt32();

        // Dígito de la fila superior (0x30–0x39).
        if (vk >= VK_0 && vk <= VK_9)
        {
            char digit = (char)('0' + (vk - VK_0));
            AppendDigit(digit);
            handled = true;
            return IntPtr.Zero;
        }

        // Dígito del numpad (0x60–0x69).
        if (vk >= VK_N0 && vk <= VK_N9)
        {
            char digit = (char)('0' + (vk - VK_N0));
            AppendDigit(digit);
            handled = true;
            return IntPtr.Zero;
        }

        if (vk == VK_BACK)
        {
            PopDigit();
            handled = true;
            return IntPtr.Zero;
        }

        if (vk == VK_ESCAPE)
        {
            ResetPin();
            handled = true;
            return IntPtr.Zero;
        }

        // Cualquier otra tecla → absorbida silenciosamente. Esto sigue
        // cumpliendo la regla de Fase 2: el overlay traga el teclado y
        // no deja que Alt+F4, Ctrl+W, etc. lleguen al proceso protegido.
        return IntPtr.Zero;
    }

    // ----------------------------------------------------------------
    //  Buffer de PIN + UI feedback
    // ----------------------------------------------------------------

    private void AppendDigit(char digit)
    {
        if (_pinBuffer.Length >= PinLength) return;

        _pinBuffer.Append(digit);
        PinStatusText.Text = string.Empty;
        UpdatePinDots();

        if (_pinBuffer.Length == PinLength)
        {
            string pin = _pinBuffer.ToString();
            PinSubmitted?.Invoke(this, pin);
        }
    }

    private void PopDigit()
    {
        if (_pinBuffer.Length == 0) return;
        _pinBuffer.Length--;
        UpdatePinDots();
    }

    private void ResetPin()
    {
        if (_pinBuffer.Length == 0) return;
        _pinBuffer.Clear();
        UpdatePinDots();
        PinStatusText.Text = string.Empty;
    }

    private void UpdatePinDots()
    {
        var filled   = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xF0));
        var transparent = (Brush)Brushes.Transparent;

        PinDot1.Fill = _pinBuffer.Length >= 1 ? filled : transparent;
        PinDot2.Fill = _pinBuffer.Length >= 2 ? filled : transparent;
        PinDot3.Fill = _pinBuffer.Length >= 3 ? filled : transparent;
        PinDot4.Fill = _pinBuffer.Length >= 4 ? filled : transparent;
    }

    /// <summary>
    /// Llamado por el coordinador cuando el PIN suministrado fue
    /// rechazado (mal PIN o lockout). Limpia el buffer, anima sacudida
    /// y muestra el mensaje.
    /// </summary>
    public void NotifyPinRejected(string statusMessage)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<string>(NotifyPinRejected), statusMessage);
            return;
        }

        _pinBuffer.Clear();
        UpdatePinDots();
        PinStatusText.Text = statusMessage;
        PlayShake();
    }

    private void PlayShake()
    {
        var shake = new DoubleAnimationUsingKeyFrames();
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0,   KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-8,  KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(40))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(8,   KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-6,  KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(6,   KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0,   KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))));

        PinShakeTransform.BeginAnimation(TranslateTransform.XProperty, shake);
    }
}
