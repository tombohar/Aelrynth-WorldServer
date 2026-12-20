namespace Aelrynth.Overlay;

/// <summary>
/// Settings.json in this mod's folder (created from Settings.default.json on first start).
/// Relative paths are relative to the server's folder.
/// </summary>
public class Settings
{
    public const string FileName = "Settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Folder of supplementary DATs. Each file has the name of the DAT it layers over and holds only added or changed records.</summary>
    public string SupplementaryDatDirectory { get; set; } = "SupplementaryDats";

    /// <summary>If false (the default), merged records do not raise the DAT iterations reported to clients, so a stock client with retail DATs still looks up to date.</summary>
    public bool SupplementChangesIterations { get; set; }

    /// <summary>Serve the merged records to patched clients over HTTP (TCP, on the game port number unless OverlayHttpPort is set).</summary>
    public bool OverlayHttpEnabled { get; set; } = true;

    /// <summary>0 = the game port. The game protocol itself only uses UDP.</summary>
    public int OverlayHttpPort { get; set; }

    /// <summary>Also write manifest, rec/{id} and patch here so a web server such as nginx can serve them over HTTPS. Empty = off.</summary>
    public string OverlayExportDirectory { get; set; } = "";

    /// <summary>Folder holding acoverlay.dll, version.txt and acoverlay.sig, offered to patched clients as an update.</summary>
    public string ClientPatchDirectory { get; set; } = "ClientPatch";

    /// <summary>Only let clients that fetched from the overlay endpoint recently log in. An honest-player gate, not authentication.</summary>
    public bool RequirePatchedClient { get; set; }

    public static string ResolveDirectory(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);

    public static Settings Load(string modPath)
    {
        var path = Path.Combine(modPath, FileName);

        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions) ?? new Settings();

            var shipped = Path.Combine(modPath, "Settings.default.json");
            var created = File.Exists(shipped)
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(shipped), JsonOptions) ?? new Settings()
                : new Settings();
            created.Save(modPath);
            ModManager.Log($"[{Mod.Name}] wrote default settings to {path}");
            return created;
        }
        catch (Exception ex)
        {
            ModManager.Log($"[{Mod.Name}] could not read {path}, using defaults: {ex.Message}", ModManager.LogLevel.Error);
            return new Settings();
        }
    }

    public void Save(string modPath)
    {
        try
        {
            Directory.CreateDirectory(modPath);
            var path = Path.Combine(modPath, FileName);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, JsonOptions));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex)
        {
            ModManager.Log($"[{Mod.Name}] could not save settings: {ex.Message}", ModManager.LogLevel.Error);
        }
    }
}
