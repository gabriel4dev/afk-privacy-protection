using Velopack;
using Velopack.Sources;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Estados del flujo de update visibles para la UI.
/// </summary>
public enum UpdateState
{
    Idle,
    Checking,
    Downloading,
    ReadyToApply,
    UpToDate,
    NotInstalledViaVelopack,
    Error
}

/// <summary>
/// Información concisa sobre la versión disponible.
/// </summary>
public sealed record UpdateAvailable(string Version);

/// <summary>
/// Envoltura sobre <see cref="UpdateManager"/> de Velopack.
///
/// Estrategia de operación:
///   • Check al arrancar la app (background, no bloqueante).
///   • Si hay nueva versión, descarga el delta en background.
///   • Cuando descarga termina, dispara <see cref="StateChanged"/> con
///     <c>ReadyToApply</c>. La UI muestra banner / tray notification.
///   • Usuario hace clic en "Aplicar y reiniciar" → ApplyAndRestart().
///
/// Comportamiento en modo dev:
///   • <see cref="UpdateManager.IsInstalled"/> retorna false cuando la
///     app se ejecuta desde bin/Debug, bin/Release, o cualquier ruta
///     que no sea la del instalador Velopack. En ese caso, no hacemos
///     check y reportamos <c>NotInstalledViaVelopack</c>.
///
/// ⚠️ Configuración necesaria antes del primer release:
///   1. Crear repo GitHub.
///   2. Generar un Personal Access Token con scope <c>repo</c> (read).
///   3. Editar las constantes <c>GitHubRepoUrl</c> y
///      <c>GitHubAccessToken</c> de esta clase.
///   4. (Para repo público: AccessToken puede quedar null.)
/// </summary>
public sealed class UpdateService
{
    // ⚠️ PLACEHOLDER — reemplazar al crear el repo.
    //
    // Para repo PÚBLICO: solo necesitás el URL; AccessToken puede ser null.
    // Para repo PRIVADO: AccessToken con scope `repo:status` o `repo` (read).
    //
    // SEGURIDAD: si el repo es privado, este token queda embebido en el
    // binario distribuido. Cualquier usuario con la app puede extraerlo y
    // leer las releases. Aceptable para distribución privada/beta.
    private const string GitHubRepoUrl     = "https://github.com/gabriel4dev/afk-privacy-protection";
    private const string GitHubAccessToken = "";  // vacío: repo público, no requiere token

    private UpdateManager? _manager;
    private UpdateInfo?    _pending;

    public UpdateState State { get; private set; } = UpdateState.Idle;
    public UpdateAvailable? Available { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Notificación de cambio de estado para la UI.</summary>
    public event EventHandler<UpdateState>? StateChanged;

    public UpdateService()
    {
        try
        {
            var source = string.IsNullOrEmpty(GitHubAccessToken)
                ? new GithubSource(GitHubRepoUrl, accessToken: null, prerelease: false)
                : new GithubSource(GitHubRepoUrl, GitHubAccessToken, prerelease: false);

            _manager = new UpdateManager(source);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            SetState(UpdateState.Error);
        }
    }

    /// <summary>
    /// Verifica el feed remoto y, si hay versión más nueva, la descarga
    /// en background. Pensado para llamarse al arranque de la app.
    /// </summary>
    public async Task CheckAndDownloadAsync()
    {
        if (_manager is null) return;

        if (!_manager.IsInstalled)
        {
            SetState(UpdateState.NotInstalledViaVelopack);
            return;
        }

        try
        {
            SetState(UpdateState.Checking);
            var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null)
            {
                SetState(UpdateState.UpToDate);
                return;
            }

            _pending = info;
            Available = new UpdateAvailable(info.TargetFullRelease.Version.ToString());
            SetState(UpdateState.Downloading);

            await _manager.DownloadUpdatesAsync(info).ConfigureAwait(false);
            SetState(UpdateState.ReadyToApply);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            SetState(UpdateState.Error);
        }
    }

    /// <summary>
    /// Cierra la app y aplica la actualización. Velopack lanza el helper
    /// que reemplaza los binarios y relanza el .exe.
    /// </summary>
    public void ApplyAndRestart()
    {
        if (_manager is null || _pending is null) return;
        _manager.ApplyUpdatesAndRestart(_pending);
    }

    private void SetState(UpdateState s)
    {
        State = s;
        StateChanged?.Invoke(this, s);
    }
}
