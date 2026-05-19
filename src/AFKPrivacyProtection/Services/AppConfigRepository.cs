using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AFKPrivacyProtection.Services;

/// <summary>
/// Configuración serializable de la app. Las propiedades de seguridad
/// (PIN, contador de fallos) NO se incluyen aquí — eso vive cifrado en
/// <c>pin.bin</c> via DPAPI. Aquí solo guardamos preferencias.
/// </summary>
public sealed class AppConfig
{
    [JsonPropertyName("blacklist")]
    public List<string> Blacklist { get; set; } = new();

    [JsonPropertyName("inactivityEnabled")]
    public bool InactivityEnabled { get; set; } = true;

    [JsonPropertyName("inactivityMinutes")]
    public int InactivityMinutes { get; set; } = 5;

    /// <summary>
    /// Marca si el config se cargó desde disco. Si <c>false</c>, es la
    /// primera ejecución y se aplican defaults sembrados (ej. notepad
    /// en la blacklist como demo).
    /// </summary>
    [JsonIgnore]
    public bool IsFirstRun { get; set; }
}

/// <summary>
/// Persistencia atómica de <see cref="AppConfig"/> en
/// <c>%APPDATA%\AFKPrivacyProtection\config.json</c>.
///
/// Estrategia de escritura:
///   • Serializa a <c>config.json.tmp</c>.
///   • <c>File.Move</c> atómico sobre el archivo final.
///   • Si el proceso muere durante la escritura, el archivo viejo
///     permanece intacto.
///
/// Estrategia de lectura:
///   • Si el archivo no existe → primer arranque, defaults con
///     <c>IsFirstRun=true</c>.
///   • Si el JSON está corrupto → defaults, conservando el archivo
///     dañado como <c>config.json.bad</c> para forensia.
/// </summary>
public sealed class AppConfigRepository
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AFKPrivacyProtection");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string ConfigFilePath => ConfigPath;

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath))
            return new AppConfig { IsFirstRun = true };

        try
        {
            string json = File.ReadAllText(ConfigPath);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (cfg is null) return new AppConfig { IsFirstRun = true };
            cfg.IsFirstRun = false;
            return cfg;
        }
        catch (JsonException)
        {
            // Archivo corrupto: lo movemos para diagnóstico y arrancamos limpio.
            TryQuarantineBadConfig();
            return new AppConfig { IsFirstRun = true };
        }
        catch (IOException)
        {
            return new AppConfig { IsFirstRun = true };
        }
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        Directory.CreateDirectory(ConfigDir);

        string json = JsonSerializer.Serialize(config, JsonOptions);
        string tmp  = ConfigPath + ".tmp";

        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    private static void TryQuarantineBadConfig()
    {
        try
        {
            string bad = ConfigPath + ".bad";
            if (File.Exists(bad)) File.Delete(bad);
            File.Move(ConfigPath, bad);
        }
        catch
        {
            // Si no podemos cuarentenar, simplemente lo dejamos —
            // el próximo Save lo sobrescribirá.
        }
    }
}
