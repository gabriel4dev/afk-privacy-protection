using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AFKPrivacyProtection.Interop;

/// <summary>
/// Capa estática de interoperabilidad con la API nativa de Windows (Win32).
/// Expone exclusivamente las firmas P/Invoke estrictamente requeridas por
/// el motor de monitoreo (Fase 1). No mantiene estado mutable.
/// </summary>
public static class Win32WindowManager
{
    // ============================================================
    //  Constantes de eventos del subsistema accesible (WinEvents)
    // ============================================================

    /// <summary>Una ventana ha tomado el foco del sistema (foreground).</summary>
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

    /// <summary>Una ventana se ha movido o redimensionado.</summary>
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;

    // ============================================================
    //  Flags de SetWinEventHook
    // ============================================================

    /// <summary>Recibir eventos de cualquier proceso del sistema (out-of-context).</summary>
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    /// <summary>Omitir eventos generados por el propio proceso (evita loops).</summary>
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    /// <summary>Omitir eventos generados por el propio hilo.</summary>
    public const uint WINEVENT_SKIPOWNTHREAD = 0x0001;

    // ============================================================
    //  Identificadores de objeto pasados a la callback
    // ============================================================

    /// <summary>El evento afecta a la ventana completa.</summary>
    public const int OBJID_WINDOW = 0;

    /// <summary>El evento afecta al cursor del sistema.</summary>
    public const int OBJID_CURSOR = -9;

    /// <summary>CHILDID_SELF — el evento se refiere al objeto en sí, no a uno hijo.</summary>
    public const int CHILDID_SELF = 0;

    // ============================================================
    //  Estructuras nativas
    // ============================================================

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width  => Right - Left;
        public readonly int Height => Bottom - Top;

        public override readonly string ToString()
            => $"[L={Left}, T={Top}, R={Right}, B={Bottom}, W={Width}, H={Height}]";
    }

    // ============================================================
    //  Delegado para WinEventProc
    // ============================================================

    /// <summary>
    /// Firma de callback exigida por SetWinEventHook. El sistema invoca
    /// este delegado desde el bucle de mensajes del hilo que registró el
    /// hook (modo OUTOFCONTEXT), por lo que NO debe bloquearse.
    /// </summary>
    public delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint   eventType,
        IntPtr hwnd,
        int    idObject,
        int    idChild,
        uint   dwEventThread,
        uint   dwmsEventTime);

    // ============================================================
    //  P/Invoke — user32.dll
    // ============================================================

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWinEventHook(
        uint               eventMin,
        uint               eventMax,
        IntPtr             hmodWinEventProc,
        WinEventDelegate   lpfnWinEventProc,
        uint               idProcess,
        uint               idThread,
        uint               dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// Reposiciona, redimensiona y/o cambia el Z-order de una ventana.
    /// Es la API principal de Fase 2 para anclar el overlay al objetivo.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int    X,
        int    Y,
        int    cx,
        int    cy,
        uint   uFlags);

    /// <summary>
    /// Lectura de propiedades extendidas (64-bit safe). En x64 .NET la
    /// firma correcta es SetWindowLongPtrW; el sistema marshala como
    /// IntPtr nativo (8 bytes), evitando truncamientos en banderas de
    /// estilo extendido.
    /// </summary>
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetActiveWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo,
        [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    // ============================================================
    //  P/Invoke — Idle detection (Fase 3)
    //  GetLastInputInfo es polling puro: NO instala hooks globales,
    //  por lo que es seguro contra Anti-Cheat (EAC, Vanguard, etc.).
    // ============================================================

    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("kernel32.dll")]
    public static extern uint GetTickCount();

    // ============================================================
    //  P/Invoke — Hotkeys (Fase 3)
    //  RegisterHotKey usa el subsistema legítimo de WM_HOTKEY del SO.
    //  NO es un hook → Anti-Cheat safe.
    // ============================================================

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const uint MOD_NONE     = 0x0000;
    public const uint MOD_ALT      = 0x0001;
    public const uint MOD_CONTROL  = 0x0002;
    public const uint MOD_SHIFT    = 0x0004;
    public const uint MOD_WIN      = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public const int WM_HOTKEY  = 0x0312;
    public const int WM_KEYDOWN = 0x0100;

    // ============================================================
    //  P/Invoke — Multi-monitor / DPI (Fase 5)
    // ============================================================

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);

    public const uint MONITOR_DEFAULTTONULL    = 0x00000000;
    public const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    public enum MonitorDpiType
    {
        Effective = 0,   // En Per-Monitor V2 es el valor que usa Windows internamente
        Angular   = 1,
        Raw       = 2,
    }

    [DllImport("shcore.dll", SetLastError = true)]
    public static extern int GetDpiForMonitor(
        IntPtr             hmonitor,
        MonitorDpiType     dpiType,
        out uint           dpiX,
        out uint           dpiY);

    // ============================================================
    //  P/Invoke — Inspección de clase de ventana (Fase 5)
    // ============================================================

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    /// <summary>
    /// Devuelve la clase Win32 de una ventana (ej. <c>"Progman"</c>,
    /// <c>"WorkerW"</c>, <c>"Notepad"</c>). Cadena vacía si falla.
    /// </summary>
    public static string GetWindowClassName(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return string.Empty;
        var sb = new StringBuilder(256);
        int read = GetClassNameW(hWnd, sb, sb.Capacity);
        return read > 0 ? sb.ToString() : string.Empty;
    }

    /// <summary>
    /// Detecta si <paramref name="hWnd"/> es la ventana del shell (escritorio
    /// de Windows). Esto ocurre con <c>Win+D</c>, <c>Win+M</c>, click en el
    /// botón "Show Desktop", o cuando el shell se reinicia. Las dos clases
    /// posibles son <c>Progman</c> (clásica) y <c>WorkerW</c> (cuando hay
    /// wallpaper animado o ciertas configs de Win10/11).
    /// </summary>
    public static bool IsDesktopWindow(IntPtr hWnd)
    {
        string cls = GetWindowClassName(hWnd);
        return cls == "Progman" || cls == "WorkerW";
    }

    /// <summary>
    /// DPI efectivo del monitor donde reside <paramref name="hWnd"/>. Útil
    /// para diagnóstico cuando una ventana cruza entre monitores 4K@200%
    /// y 1080p@100%. Devuelve 96 (escala 100%) si no se puede determinar.
    /// </summary>
    public static uint GetWindowDpi(IntPtr hWnd)
    {
        IntPtr monitor = MonitorFromWindow(hWnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return 96;

        if (GetDpiForMonitor(monitor, MonitorDpiType.Effective, out uint dpiX, out _) == 0)
            return dpiX;

        return 96;
    }

    // ----- ShowWindow commands
    public const int SW_HIDE             = 0;
    public const int SW_SHOWNOACTIVATE   = 4;
    public const int SW_SHOW             = 5;

    // ----- GetWindowLongPtr / SetWindowLongPtr indices
    public const int GWL_STYLE   = -16;
    public const int GWL_EXSTYLE = -20;

    // ----- Window styles (subset)
    public const long WS_VISIBLE = 0x10000000L;

    // ----- Extended window styles (subset relevante para overlays)
    public const long WS_EX_TOOLWINDOW = 0x00000080L;  // oculta de Alt+Tab
    public const long WS_EX_NOACTIVATE = 0x08000000L;  // no robar foco al mostrar
    public const long WS_EX_TOPMOST    = 0x00000008L;  // Z-order superior

    // ----- SetWindowPos hWndInsertAfter
    public static readonly IntPtr HWND_TOPMOST    = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST  = new(-2);
    public static readonly IntPtr HWND_TOP        = new(0);
    public static readonly IntPtr HWND_BOTTOM     = new(1);

    // ----- SetWindowPos uFlags
    public const uint SWP_NOSIZE         = 0x0001;
    public const uint SWP_NOMOVE         = 0x0002;
    public const uint SWP_NOZORDER       = 0x0004;
    public const uint SWP_NOACTIVATE     = 0x0010;
    public const uint SWP_FRAMECHANGED   = 0x0020;
    public const uint SWP_SHOWWINDOW     = 0x0040;
    public const uint SWP_HIDEWINDOW     = 0x0080;
    public const uint SWP_NOOWNERZORDER  = 0x0200;
    public const uint SWP_NOSENDCHANGING = 0x0400;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    // ============================================================
    //  P/Invoke — kernel32.dll
    // ============================================================

    /// <summary>Apertura de un handle de proceso por PID (modo limitado).</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(
        uint processAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetCurrentThreadId();

    /// <summary>
    /// Devuelve la ruta completa del ejecutable del proceso, usando el
    /// formato Win32 (no NT). Disponible desde Windows Vista.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageNameW(
        IntPtr        hProcess,
        uint          dwFlags,
        StringBuilder lpExeName,
        ref uint      lpdwSize);

    /// <summary>PROCESS_QUERY_LIMITED_INFORMATION — derecho mínimo necesario.</summary>
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    // ============================================================
    //  Helpers de alto nivel
    // ============================================================

    /// <summary>
    /// Traduce un handle de ventana (<paramref name="hWnd"/>) al nombre
    /// del ejecutable que la posee (ej: "chrome.exe"). Es resistente a
    /// procesos que mueren durante la consulta y a denegaciones por
    /// integridad. Nunca lanza excepciones.
    /// </summary>
    /// <returns>
    /// Nombre del ejecutable en minúsculas, o <c>null</c> si no se pudo
    /// resolver (handle inválido, proceso terminado, acceso denegado).
    /// </returns>
    public static string? TryGetProcessNameFromHWnd(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return null;

        if (GetWindowThreadProcessId(hWnd, out uint pid) == 0 || pid == 0)
            return null;

        // Ruta rápida: System.Diagnostics.Process resuelve el módulo
        // principal sin abrir handles directos, lo que evita problemas
        // de UIPI. Si falla por integridad, recurrimos a P/Invoke directo.
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string? name = proc.ProcessName;
            if (!string.IsNullOrWhiteSpace(name))
                return name.ToLowerInvariant() + ".exe";
        }
        catch (ArgumentException)         { /* proceso muerto entre llamadas */ }
        catch (InvalidOperationException) { /* proceso ha terminado          */ }
        catch (Win32Exception)            { /* acceso denegado               */ }
        catch (Exception)                 { /* defensa final                 */ }

        // Fallback: QueryFullProcessImageName con derechos mínimos.
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
            return null;

        try
        {
            var sb   = new StringBuilder(1024);
            uint cap = (uint)sb.Capacity;

            if (!QueryFullProcessImageNameW(hProc, 0, sb, ref cap))
                return null;

            string fullPath = sb.ToString();
            return string.IsNullOrEmpty(fullPath)
                ? null
                : Path.GetFileName(fullPath).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    /// <summary>
    /// Obtiene las coordenadas absolutas en pantalla del rectángulo de la
    /// ventana indicada. Devuelve <c>false</c> si el handle ya no es válido.
    /// </summary>
    public static bool TryGetWindowRect(IntPtr hWnd, out RECT rect)
    {
        rect = default;
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return false;

        return GetWindowRect(hWnd, out rect);
    }

    /// <summary>
    /// Obtiene el título visible de la ventana. Devuelve cadena vacía si
    /// la ventana no tiene título o si el handle es inválido.
    /// </summary>
    public static string TryGetWindowTitle(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return string.Empty;

        int len = GetWindowTextLengthW(hWnd);
        if (len <= 0)
            return string.Empty;

        var sb = new StringBuilder(len + 1);
        int read = GetWindowTextW(hWnd, sb, sb.Capacity);
        return read > 0 ? sb.ToString() : string.Empty;
    }

    /// <summary>
    /// Añade banderas al estilo extendido de la ventana (read-OR-write).
    /// Devuelve el valor anterior por si el llamador necesita revertir.
    /// </summary>
    public static IntPtr AddExtendedStyle(IntPtr hWnd, long flags)
    {
        IntPtr current = GetWindowLongPtr(hWnd, GWL_EXSTYLE);
        long   merged  = current.ToInt64() | flags;
        return SetWindowLongPtr(hWnd, GWL_EXSTYLE, new IntPtr(merged));
    }

    /// <summary>
    /// Fuerza a una ventana al primer plano, sorteando las restricciones
    /// anti-focus-stealing de Windows mediante el truco de
    /// <c>AttachThreadInput</c>: temporalmente acoplamos la cola de entrada
    /// del hilo actual con la del hilo que actualmente posee el foco, lo
    /// que permite a <c>SetForegroundWindow</c> tener éxito.
    ///
    /// Imprescindible para que el overlay absorba el teclado (incluido
    /// Alt+F4) y no se quede el foco en la app protegida detrás.
    /// </summary>
    public static bool ForceForegroundWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return false;

        IntPtr currentFg = GetForegroundWindow();
        if (currentFg == hWnd)
            return true;

        uint targetThread = GetWindowThreadProcessId(hWnd, out _);
        uint thisThread   = GetCurrentThreadId();
        uint foreThread   = currentFg == IntPtr.Zero
                          ? 0
                          : GetWindowThreadProcessId(currentFg, out _);

        bool attachedFore   = false;
        bool attachedTarget = false;

        try
        {
            if (foreThread != 0 && foreThread != thisThread)
                attachedFore = AttachThreadInput(foreThread, thisThread, true);

            if (targetThread != 0 && targetThread != thisThread && targetThread != foreThread)
                attachedTarget = AttachThreadInput(targetThread, thisThread, true);

            BringWindowToTop(hWnd);
            bool ok = SetForegroundWindow(hWnd);
            SetActiveWindow(hWnd);
            SetFocus(hWnd);
            return ok;
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(targetThread, thisThread, false);
            if (attachedFore)   AttachThreadInput(foreThread,   thisThread, false);
        }
    }

    /// <summary>
    /// Determina si una ventana está oculta o minimizada (cualquiera de los
    /// dos casos implica que no se renderiza en pantalla y por tanto el
    /// overlay debe ocultarse en lugar de seguirla).
    /// </summary>
    public static bool IsHiddenOrMinimized(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
            return true;

        if (IsIconic(hWnd))
            return true;

        if (!IsWindowVisible(hWnd))
            return true;

        // Windows posiciona ventanas iconificadas legacy en (-32000,-32000).
        if (GetWindowRect(hWnd, out var r) && r.Left <= -32000 && r.Top <= -32000)
            return true;

        return false;
    }
}
