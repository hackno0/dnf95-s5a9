using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PlayerLauncher;

public sealed class LauncherConfig
{
    public static string BuiltInControlCenterUrl { get; } =
        typeof(LauncherConfig).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DefaultControlCenterUrl")?.Value
        ?? "http://127.0.0.1:28080";

    public string ControlCenterUrl { get; set; } = BuiltInControlCenterUrl;
    public string ClientDirectory { get; set; } = "";
    public string LastAccount { get; set; } = "";
    public bool RememberAccount { get; set; } = true;
    public bool TrueWidescreen { get; set; } = false;
    public string SwordmanModel { get; set; } = "original"; // original | new
    public string FighterModel { get; set; } = "original";  // original | new
    public bool EnableDisplayCompat { get; set; } = true;
    public bool EnableMultiInstance { get; set; } = true;
    public bool EnableGameNative { get; set; } = true;
    public bool EnableAutoFire { get; set; } = true;
    public int DisplayCompatPort { get; set; } = 23104;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string ExeDirectory =>
        Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;

    public static string ConfigPath => Path.Combine(ExeDirectory, "launcher.json");

    public static LauncherConfig Load()
    {
        LauncherConfig cfg;
        if (File.Exists(ConfigPath))
        {
            try { cfg = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(ConfigPath), Json) ?? new(); }
            catch { cfg = new(); }
        }
        else
        {
            cfg = new();
        }
        if (string.IsNullOrWhiteSpace(cfg.ControlCenterUrl) ||
            (cfg.ControlCenterUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
             !BuiltInControlCenterUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            cfg.ControlCenterUrl = BuiltInControlCenterUrl;
        }
        if (string.IsNullOrWhiteSpace(cfg.ClientDirectory) && File.Exists(Path.Combine(ExeDirectory, "ARAD.exe")))
            cfg.ClientDirectory = ExeDirectory;
        return cfg;
    }

    public void Save()
    {
        try { File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Json)); }
        catch { }
    }
}
