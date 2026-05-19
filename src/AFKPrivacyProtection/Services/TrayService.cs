using System.Drawing;
using System.Windows;
using SwfApp      = System.Windows.Forms;
using SwfMenu     = System.Windows.Forms.ContextMenuStrip;
using SwfMenuItem = System.Windows.Forms.ToolStripMenuItem;
using SwfSep      = System.Windows.Forms.ToolStripSeparator;
using Application = System.Windows.Application;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Envoltura limpia de <c>System.Windows.Forms.NotifyIcon</c> para vivir
/// dentro de la app WPF. Se necesita <c>UseWindowsForms=true</c> en el
/// csproj para que el SDK referencie WindowsForms y permita instanciar
/// estos tipos.
///
/// Responsabilidades:
///   • Mostrar/ocultar icono en la bandeja del sistema.
///   • Cambiar el icono según estado AFK (verde-dot = Protected).
///   • Menú contextual con tres acciones expuestas como eventos:
///     <see cref="ToggleRequested"/>, <see cref="ShowConsoleRequested"/>,
///     <see cref="ExitRequested"/>.
///   • Doble click sobre el icono → ShowConsoleRequested.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly SwfApp.NotifyIcon _notify;
    private readonly Icon              _iconNormal;
    private readonly Icon              _iconProtected;
    private readonly SwfMenuItem       _toggleItem;
    private bool                       _disposed;

    public event EventHandler? ToggleRequested;
    public event EventHandler? ShowConsoleRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? CheckUpdatesRequested;

    public TrayService()
    {
        _iconNormal    = LoadEmbeddedIcon("app_icon.ico");
        _iconProtected = LoadEmbeddedIcon("app_icon_protected.ico");

        _notify = new SwfApp.NotifyIcon
        {
            Icon    = _iconNormal,
            Text    = "AFK Privacy Protection",
            Visible = true,
        };

        _notify.DoubleClick += (_, _) => ShowConsoleRequested?.Invoke(this, EventArgs.Empty);

        // Menú contextual
        var menu = new SwfMenu();
        _toggleItem = new SwfMenuItem("Activar Protección AFK", null,
            (_, _) => ToggleRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(_toggleItem);

        menu.Items.Add(new SwfMenuItem("Mostrar consola", null,
            (_, _) => ShowConsoleRequested?.Invoke(this, EventArgs.Empty)));

        menu.Items.Add(new SwfSep());

        menu.Items.Add(new SwfMenuItem("Buscar actualizaciones...", null,
            (_, _) => CheckUpdatesRequested?.Invoke(this, EventArgs.Empty)));

        menu.Items.Add(new SwfSep());

        menu.Items.Add(new SwfMenuItem("Salir", null,
            (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty)));

        _notify.ContextMenuStrip = menu;
    }

    /// <summary>
    /// Refleja el estado de la state machine en el icono y el texto del
    /// menú. Pensado para suscribirse a <c>AfkStateMachine.StateChanged</c>.
    /// </summary>
    public void SetState(AfkState state)
    {
        if (_disposed) return;

        if (state == AfkState.Protected)
        {
            _notify.Icon       = _iconProtected;
            _notify.Text       = "AFK Privacy Protection — PROTEGIDO";
            _toggleItem.Text   = "Desactivar Protección AFK";
        }
        else
        {
            _notify.Icon       = _iconNormal;
            _notify.Text       = "AFK Privacy Protection";
            _toggleItem.Text   = "Activar Protección AFK";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notify.Visible = false;
        _notify.Dispose();
        _iconNormal.Dispose();
        _iconProtected.Dispose();
    }

    /// <summary>
    /// Carga un .ico empotrado como <c>&lt;Resource&gt;</c> en el ensamblado.
    /// Usa el sistema pack-URI de WPF y construye un
    /// <c>System.Drawing.Icon</c> consumible por NotifyIcon.
    /// </summary>
    private static Icon LoadEmbeddedIcon(string fileName)
    {
        var uri = new Uri($"pack://application:,,,/Assets/{fileName}", UriKind.Absolute);
        var info = Application.GetResourceStream(uri)
                   ?? throw new InvalidOperationException(
                          $"Recurso no encontrado: Assets/{fileName}");
        using var stream = info.Stream;
        return new Icon(stream);
    }
}
