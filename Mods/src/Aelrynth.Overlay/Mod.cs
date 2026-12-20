namespace Aelrynth.Overlay;

/// <summary>
/// Custom-DAT support for stock clients, as a mod so the server source can stay identical to upstream:
///   - DatMerge: layers supplementary DATs over the retail ones while the server reads them
///   - OverlayServer: serves the merged records to clients carrying the client patch (AcclientDatMerging)
///   - LoginGate: optionally refuses logins from addresses that have not fetched from the endpoint
///   - HouseCells: house tables for the Aelrynth mansion
/// Mods are loaded before the server opens its DATs, which is what lets the merge patch the reader.
/// </summary>
public class Mod : IHarmonyMod
{
    public static readonly string Name = typeof(Mod).Assembly.GetName().Name!;

    public static readonly string HarmonyId = $"mod.{Name.ToLowerInvariant()}";

    public static readonly string ModPath = Path.Combine(ModManager.ModPath, Name);

    public static Settings Settings { get; set; } = new();

    private Harmony? _harmony;
    private bool _disposed;

    public void Initialize()
    {
        try
        {
            // Harmony 2.3.x cannot patch anything on .NET 10; saying so beats a mod that looks loaded and does nothing.
            var harmonyVersion = typeof(Harmony).Assembly.GetName().Version;
            if (harmonyVersion is null || (harmonyVersion < new System.Version(2, 4, 0) && Environment.Version.Major >= 10))
            {
                ModManager.Log($"[{Name}] NOT ACTIVE: the server loaded Harmony {harmonyVersion}, which cannot patch methods on .NET {Environment.Version.Major}. " +
                               "Put Harmony 2.4.2 (the net10.0 build of 0Harmony.dll) next to ACE.Server.dll (the Aelrynth build script does this).",
                               ModManager.LogLevel.Error);
                return;
            }

            Settings = Settings.Load(ModPath);

            HouseCells.Apply();

            _harmony = new Harmony(HarmonyId);
            _harmony.PatchAllUncategorized(typeof(Mod).Assembly);

            ModManager.Log($"[{Name}] active - supplementary DATs from {Settings.ResolveDirectory(Settings.SupplementaryDatDirectory)}, " +
                           $"overlay endpoint {(Settings.OverlayHttpEnabled ? "on" : "off")}, patched client {(Settings.RequirePatchedClient ? "required" : "not required")}");
        }
        catch (Exception ex)
        {
            ModManager.Log($"[{Name}] failed to initialize: {ex}", ModManager.LogLevel.Error);
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
        {
            OverlayServer.Stop();
            _harmony?.UnpatchAll(HarmonyId);
            _harmony = null;
            ModManager.Log($"[{Name}] shut down");
        }

        _disposed = true;
    }
}
