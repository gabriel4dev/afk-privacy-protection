using System.Windows;
using System.Windows.Threading;
using Velopack;
using Application = System.Windows.Application;
using MessageBox  = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage  = System.Windows.MessageBoxImage;

namespace AFKPrivacyProtection;

public partial class App : Application
{
    /// <summary>
    /// True cuando la app se invocó con <c>--silent</c> (típicamente desde
    /// el autostart registrado por el instalador). En este modo MainWindow
    /// se oculta tras Loaded y solo el tray icon queda visible.
    /// </summary>
    public static bool StartSilent { get; private set; }

    /// <summary>
    /// Mutex nombrado para garantizar instancia única. Nombre intencionalmente
    /// igual al <c>AppMutex</c> declarado en el instalador Inno Setup, de
    /// forma que ambos coordinan: el instalador no se ejecuta si la app
    /// está corriendo, y ahora la app tampoco se duplica.
    ///
    /// El mutex es per-user (namespace Local). Cada cuenta Windows puede
    /// tener su propia instancia; lo que evitamos es que un único usuario
    /// abra dos copias simultáneas.
    /// </summary>
    private const string SingleInstanceMutexName = "AFKPrivacyProtection.Mutex";

    private static System.Threading.Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Velopack DEBE ejecutarse primero. Procesa los hooks especiales
        // del instalador (--squirrel-install, --squirrel-firstrun, etc.)
        // y termina el proceso silenciosamente cuando corresponde. Si la
        // app se invocó normalmente, esta llamada retorna y seguimos.
        VelopackApp.Build()
            .OnFirstRun(_ =>
            {
                // Marcador en log para diagnosticar primer arranque post-install.
                // No mostramos UI especial — la app sigue su flujo normal.
            })
            .Run();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        StartSilent = e.Args.Any(a =>
            string.Equals(a, "--silent",  StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "-s",        StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/silent",   StringComparison.OrdinalIgnoreCase));

        // ----- Single-instance enforcement -----
        // Mutex.OpenExisting lanza si no existe; en su lugar usamos el ctor
        // con `out createdNew` para detectar atómicamente.
        _singleInstanceMutex = new System.Threading.Mutex(
            initiallyOwned: true,
            name:           SingleInstanceMutexName,
            createdNew:     out bool createdNew);

        if (!createdNew)
        {
            // Otra instancia ya está corriendo. No mostramos MessageBox si
            // se invocó con --silent (típicamente desde autostart al boot —
            // si el usuario ya tenía la app abierta de antes, el segundo
            // lanzamiento debe morir en silencio).
            if (!StartSilent)
            {
                MessageBox.Show(
                    "AFK Privacy Protection ya está corriendo.\n\n" +
                    "Buscá el icono en la bandeja del sistema (esquina inferior derecha).",
                    "AFK Privacy Protection",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            // Liberamos el handle del mutex que abrimos pero no creamos.
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;

            Shutdown(0);
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { /* defensa */ }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(
        object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ShowFatal("Dispatcher", e.Exception);
        e.Handled = true;
        Current.Shutdown(1);
    }

    private static void OnDomainUnhandledException(
        object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            ShowFatal("AppDomain", ex);
        else
            ShowFatal("AppDomain", new Exception(e.ExceptionObject?.ToString() ?? "unknown"));
    }

    /// <summary>
    /// En lugar de tragar la excepción silenciosamente (zombie-process),
    /// la mostramos en un MessageBox visible. Permite ver el stack real
    /// durante desarrollo sin necesidad de Visual Studio Debugger.
    /// </summary>
    private static void ShowFatal(string origin, Exception ex)
    {
        try
        {
            string msg = $"[{origin}] {ex.GetType().Name}: {ex.Message}\n\n{ex}";
            MessageBox.Show(
                msg,
                "AFK Privacy Protection — Unhandled Exception",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Si MessageBox tampoco se puede mostrar, no podemos hacer más.
        }
    }
}
