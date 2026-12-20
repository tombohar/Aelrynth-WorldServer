namespace Aelrynth.Overlay;

public static class Commands
{
    [CommandHandler("overlay", AccessLevel.Admin, CommandHandlerFlag.None, 0,
        "Client-patch overlay: status, or turn the client-patch requirement on or off.",
        "/overlay [ status | gate on | gate off ]")]
    public static void HandleOverlay(ISession session, params string[] parameters)
    {
        var s = Mod.Settings;

        if (parameters.Length >= 2 && parameters[0].Equals("gate", StringComparison.OrdinalIgnoreCase))
        {
            var on = parameters[1].Equals("on", StringComparison.OrdinalIgnoreCase);
            if (on || parameters[1].Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                s.RequirePatchedClient = on;
                s.Save(Mod.ModPath);
                Reply(session, $"Client patch is now {(on ? "REQUIRED" : "not required")} to log in.");
                return;
            }
        }

        Reply(session,
            $"{Mod.Name}: supplementary DATs from {Settings.ResolveDirectory(s.SupplementaryDatDirectory)}\n" +
            $"Overlay endpoint: {(OverlayServer.Running ? "running" : "not running")}\n" +
            $"Client patch required to log in: {s.RequirePatchedClient}");
    }

    private static void Reply(ISession? session, string message)
    {
        if (session?.Player is null)
        {
            ModManager.Log(message);
            return;
        }

        foreach (var line in message.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (!string.IsNullOrWhiteSpace(text))
                session.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
        }
    }
}
