using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Resultado de un intento de verificación de PIN.
/// </summary>
public enum PinVerificationResult
{
    Ok,
    Wrong,
    LockedOut
}

/// <summary>
/// Almacén local del PIN del propietario.
///
/// Política:
///   • Nunca se persiste el PIN en claro. Calculamos SHA-256 y ciframos
///     ese hash con DPAPI (scope CurrentUser) → solo descifrable por el
///     usuario actual de Windows en esta misma máquina.
///   • La comparación usa <see cref="CryptographicOperations.FixedTimeEquals"/>
///     para mitigar ataques de timing aunque el PIN sea numérico corto.
///   • Backoff: 5 fallos consecutivos → 30 s de bloqueo. El estado de
///     fallos es en memoria (se reinicia con la app, intencionalmente:
///     un atacante remoto no puede persistir el lockout reiniciando).
///
/// Persistencia:
///   • <c>%APPDATA%\AFKPrivacyProtection\pin.bin</c>
///   • Si el archivo se borra, equivale a "no hay PIN configurado".
/// </summary>
public sealed class SecurityService
{
    private static readonly string PinDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AFKPrivacyProtection");

    private static readonly string PinPath = Path.Combine(PinDirectory, "pin.bin");

    private const int    MaxFailuresBeforeLockout = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromSeconds(30);

    private int       _failureCount;
    private DateTime? _lockoutUntilUtc;
    private readonly object _gate = new();

    public bool HasPin() => File.Exists(PinPath);

    /// <summary>
    /// Configura un nuevo PIN. Sobrescribe el anterior si existía.
    /// Caller debe validar el formato (longitud, dígitos) antes de llamar.
    /// </summary>
    public void SetPin(string pin)
    {
        if (string.IsNullOrEmpty(pin))
            throw new ArgumentException("PIN no puede estar vacío.", nameof(pin));

        byte[] hashed    = SHA256.HashData(Encoding.UTF8.GetBytes(pin));
        byte[] encrypted = ProtectedData.Protect(
            hashed, optionalEntropy: null, DataProtectionScope.CurrentUser);

        Directory.CreateDirectory(PinDirectory);
        File.WriteAllBytes(PinPath, encrypted);

        lock (_gate)
        {
            _failureCount    = 0;
            _lockoutUntilUtc = null;
        }
    }

    /// <summary>
    /// Verifica el PIN suministrado contra el almacenado. Aplica backoff.
    /// </summary>
    public PinVerificationResult Verify(string pin)
    {
        if (string.IsNullOrEmpty(pin))
            return PinVerificationResult.Wrong;

        lock (_gate)
        {
            if (_lockoutUntilUtc is { } until && DateTime.UtcNow < until)
                return PinVerificationResult.LockedOut;

            _lockoutUntilUtc = null;
        }

        if (!HasPin())
            return PinVerificationResult.Wrong;

        bool match;
        try
        {
            byte[] encrypted = File.ReadAllBytes(PinPath);
            byte[] stored    = ProtectedData.Unprotect(
                encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            byte[] candidate = SHA256.HashData(Encoding.UTF8.GetBytes(pin));
            match = CryptographicOperations.FixedTimeEquals(stored, candidate);
        }
        catch (CryptographicException)
        {
            // DPAPI no pudo descifrar (cambio de usuario, corrupción).
            return PinVerificationResult.Wrong;
        }
        catch (IOException)
        {
            return PinVerificationResult.Wrong;
        }

        lock (_gate)
        {
            if (match)
            {
                _failureCount    = 0;
                _lockoutUntilUtc = null;
                return PinVerificationResult.Ok;
            }

            _failureCount++;
            if (_failureCount >= MaxFailuresBeforeLockout)
            {
                _lockoutUntilUtc = DateTime.UtcNow + LockoutDuration;
                _failureCount    = 0;
                return PinVerificationResult.LockedOut;
            }

            return PinVerificationResult.Wrong;
        }
    }

    /// <summary>Devuelve cuántos segundos quedan de bloqueo, o 0 si no hay.</summary>
    public int LockoutRemainingSeconds()
    {
        lock (_gate)
        {
            if (_lockoutUntilUtc is { } until)
            {
                int s = (int)Math.Ceiling((until - DateTime.UtcNow).TotalSeconds);
                return Math.Max(0, s);
            }
            return 0;
        }
    }
}
