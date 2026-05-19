using System.IO;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Categoría de evento. Determina si una línea de log se muestra en la
/// UI principal o solo se persiste a disco para soporte técnico.
/// </summary>
public enum LogCategory
{
    /// <summary>
    /// Evento significativo para el usuario final: transiciones de estado,
    /// errores, autenticación, cambios de blacklist por el usuario, etc.
    /// Va tanto a la UI como al archivo.
    /// </summary>
    UserVisible,

    /// <summary>
    /// Telemetría detallada (foreground events, location changes, ticks
    /// de inactividad, cambios de monitor/DPI). Útil para diagnóstico
    /// y soporte. Va SOLO al archivo, nunca a la UI.
    /// </summary>
    Diagnostic
}

/// <summary>
/// Logger persistente con rotación binaria.
///
/// Estrategia de retención:
///   • Archivo actual: <c>%APPDATA%\AFKPrivacyProtection\app.log</c>
///   • Al alcanzar 1 MB, se rota a <c>app.log.1</c> (sobrescribe el previo)
///     y se inicia un nuevo <c>app.log</c> limpio.
///   • Total de espacio en disco acotado: 2 MB.
///
/// Thread-safety:
///   • Escrituras serializadas por lock. No es de alto throughput pero
///     es suficiente para una app interactiva con &lt;10 eventos/seg.
///   • Si la escritura falla (disco lleno, archivo bloqueado), la
///     excepción se traga silenciosamente — el logging no debe tirar
///     funcionalidad principal de la app.
/// </summary>
public sealed class FileLogger : IDisposable
{
    private const long MaxBytesBeforeRotation = 1 * 1024 * 1024; // 1 MB

    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AFKPrivacyProtection");

    private static readonly string CurrentPath = Path.Combine(Dir, "app.log");
    private static readonly string ArchivePath = Path.Combine(Dir, "app.log.1");

    private readonly object _gate = new();
    private bool _disposed;

    public string LogFilePath => CurrentPath;

    public FileLogger()
    {
        try
        {
            Directory.CreateDirectory(Dir);
        }
        catch
        {
            // Sin permisos para crear el directorio: el logger queda inerte.
        }
    }

    /// <summary>
    /// Escribe una línea con timestamp y categoría. Cualquier fallo se
    /// suprime: el logging no puede tirar la app.
    /// </summary>
    public void Write(LogCategory category, string line)
    {
        if (_disposed) return;

        string formatted = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{category}] {line}";

        lock (_gate)
        {
            try
            {
                RotateIfNeeded();
                File.AppendAllText(CurrentPath, formatted + Environment.NewLine);
            }
            catch
            {
                // Logger inerte: no propagamos al caller.
            }
        }
    }

    private void RotateIfNeeded()
    {
        try
        {
            var fi = new FileInfo(CurrentPath);
            if (!fi.Exists || fi.Length < MaxBytesBeforeRotation) return;

            if (File.Exists(ArchivePath))
                File.Delete(ArchivePath);

            File.Move(CurrentPath, ArchivePath);
        }
        catch
        {
            // Si la rotación falla, continuamos escribiendo en el archivo
            // actual aunque exceda el límite. Mejor un log grande que
            // perder eventos.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }
}
