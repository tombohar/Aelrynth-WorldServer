namespace Aelrynth.Overlay;

/// <summary>
/// Optional gate: only clients that carry the client patch may log in. The patch fetches from the overlay endpoint every
/// time the game starts, so an address that has not done so recently is an unpatched client, which would be shown retail
/// data where this server's custom content should be. It runs before an account is created or another session is booted,
/// and server-list pings (which log in without a password) are left alone.
///
/// This is an honest-player gate, not authentication: anyone who fetches the manifest by hand gets through.
/// </summary>
[HarmonyPatch]
internal static class LoginGate
{
    private static bool _warnedNoEndpoint;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(AuthenticationHandler), "DoLogin")]
    public static bool PreDoLogin(ISession session, PacketInboundLoginRequest loginRequest)
    {
        try
        {
            if (!Mod.Settings.RequirePatchedClient || loginRequest.NetAuthType < NetAuthType.AccountPassword)
                return true;

            if (!OverlayServer.Running)
            {
                if (!_warnedNoEndpoint)
                {
                    _warnedNoEndpoint = true;
                    ModManager.Log($"[{Mod.Name}] RequirePatchedClient is on, but the overlay endpoint is not running, so the check is not being applied.", ModManager.LogLevel.Warn);
                }

                return true;
            }

            if (OverlayServer.IsPatched(session.EndPointC2S.Address))
                return true;

            ModManager.Log($"[{Mod.Name}] client {loginRequest.Account} from {session.EndPointC2S.Address} refused: this address has not fetched the client patch");
            session.Terminate(SessionTerminationReason.AccountBooted,
                new GameMessageBootAccount(" because this server requires the Aelrynth client patch. Install it from https://aelrynth.com/client-patch.html and start the game again."),
                extraReason: "client patch required");
            return false;
        }
        catch (Exception ex)
        {
            // Never lock everyone out because this check failed.
            ModManager.Log($"[{Mod.Name}] login gate failed, letting the login through: {ex.Message}", ModManager.LogLevel.Error);
            return true;
        }
    }
}
