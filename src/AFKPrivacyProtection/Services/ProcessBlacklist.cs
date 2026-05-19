using System.Collections.Concurrent;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Conjunto thread-safe de nombres de ejecutables (en minúsculas) que
/// deben ser enmascarados por el GuardianOverlay cuando la protección
/// está activa. La persistencia (Fase 4) se realizará por encima de esta
/// abstracción cargando/guardando un snapshot del estado.
///
/// La comparación es por nombre de ejecutable (case-insensitive). No se
/// distingue por ruta de instalación porque varios usuarios mantienen
/// instalaciones portables o portales (Discord, navegadores Chromium).
/// </summary>
public sealed class ProcessBlacklist
{
    private readonly ConcurrentDictionary<string, byte> _set =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Se dispara cuando se añade o elimina una entrada.</summary>
    public event EventHandler? Changed;

    public bool Contains(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;
        return _set.ContainsKey(Normalize(processName));
    }

    public bool Add(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        bool added = _set.TryAdd(Normalize(processName), 0);
        if (added)
            Changed?.Invoke(this, EventArgs.Empty);
        return added;
    }

    public bool Remove(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        bool removed = _set.TryRemove(Normalize(processName), out _);
        if (removed)
            Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    public IReadOnlyCollection<string> Snapshot() =>
        _set.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Normaliza el nombre añadiendo ".exe" si falta.</summary>
    private static string Normalize(string name)
    {
        name = name.Trim().ToLowerInvariant();
        if (!name.EndsWith(".exe", StringComparison.Ordinal))
            name += ".exe";
        return name;
    }
}
