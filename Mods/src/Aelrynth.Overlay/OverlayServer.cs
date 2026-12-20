#nullable disable
using System.Diagnostics;
using System.Security.Cryptography;

namespace Aelrynth.Overlay;

/// <summary>
/// Serves the records merged from supplementary DATs to clients carrying the client patch (AcclientDatMerging).
/// The game protocol only uses UDP, so this listens on TCP, on the same port. It is read-only, answers a few plain GET
/// requests and keeps no per-client state apart from the "patched addresses" list described below:
///   /ac-overlay/manifest   "AC-OVERLAY 1", an optional "PATCH version length sha256 signature" line, one line per
///                          record (id(hex) version iteration length sha256 of what /rec/{id} sends) and "END count"
///   /ac-overlay/rec/{id}   u16 flags(0) u16 version u32 iteration, then the record bytes
///   /ac-overlay/patch      the client patch's logic DLL (only when ClientPatch\acoverlay.dll exists)
///   /ac-overlay/hello      "OK": a patched client says it is here (see the login gate below)
/// The same files can be written to a folder (Server.OverlayExportDirectory) and served by any web server over HTTPS.
/// See PROTOCOL.md in the client patch repository.
/// </summary>
public static class OverlayServer
{
    private static readonly LogShim log = new();

    private static readonly Dictionary<string, byte[]> records = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    private static string recordLines = "";
    private static TcpListener listener;

    // ---- The client patch's logic DLL ---------------------------------------------------------------------
    // Offered to patched clients that have an older one. Three files live in <server folder>\ClientPatch, produced
    // by the publisher's Sign-Release tool: acoverlay.dll, version.txt (one integer) and acoverlay.sig (128 hex
    // digits: the publisher's signature over the version and the DLL's SHA-256). Without the signature the DLL is
    // still offered, but current clients will not install it. Read when the files change; no restart is needed.
    private static string PatchDir => Settings.ResolveDirectory(Mod.Settings.ClientPatchDirectory);

    private sealed class PatchInfo
    {
        public int Version;
        public byte[] Dll;
        public string Sha;
        public string Sig;      // null if there is no acoverlay.sig
        public string Stamp;    // changes when any of the three files changes
    }

    private static PatchInfo patchCache;
    private static bool warnedUnsigned;

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static PatchInfo GetPatch()
    {
        try
        {
            var dll = new FileInfo(Path.Combine(PatchDir, "acoverlay.dll"));
            var ver = new FileInfo(Path.Combine(PatchDir, "version.txt"));
            var sig = new FileInfo(Path.Combine(PatchDir, "acoverlay.sig"));
            if (!dll.Exists || !ver.Exists)
                return patchCache = null;

            var stamp = $"{dll.Length}/{dll.LastWriteTimeUtc.Ticks}/{ver.LastWriteTimeUtc.Ticks}/{(sig.Exists ? sig.LastWriteTimeUtc.Ticks : 0)}";
            var cached = patchCache;
            if (cached != null && cached.Stamp == stamp)
                return cached;

            if (!int.TryParse(File.ReadAllText(ver.FullName).Trim(), out var version) || version <= 0)
                return patchCache = null;

            var bytes = File.ReadAllBytes(dll.FullName);
            string sigHex = null;
            if (sig.Exists)
            {
                var text = File.ReadAllText(sig.FullName).Trim().ToLowerInvariant();
                if (text.Length == 128 && text.All(Uri.IsHexDigit))
                    sigHex = text;
                else
                    log.Warn("Overlay: ClientPatch\\acoverlay.sig is not 128 hex digits; offering the patch without a signature.");
            }

            if (sigHex == null && !warnedUnsigned)
            {
                warnedUnsigned = true;
                log.Warn("Overlay: the client patch is offered WITHOUT a signature (no ClientPatch\\acoverlay.sig). Current clients will not install it.");
            }

            return patchCache = new PatchInfo { Version = version, Dll = bytes, Sha = Sha256Hex(bytes), Sig = sigHex, Stamp = stamp };
        }
        catch (Exception ex)
        {
            log.Warn($"Overlay: could not read the client patch files: {ex.Message}");
            return patchCache = null;
        }
    }

    private static byte[] manifestBytes = Array.Empty<byte>();
    private static string manifestStamp;
    private static readonly object manifestLock = new object();

    // "AC-OVERLAY 1", the PATCH line (if any), the record lines, "END <count>". The END line lets a client tell a
    // complete manifest from one that was cut off. Cached until the patch files change.
    private static byte[] Manifest()
    {
        var patch = GetPatch();
        var stamp = patch?.Stamp ?? "";
        lock (manifestLock)
        {
            if (manifestStamp == stamp && manifestBytes.Length > 0)
                return manifestBytes;

            var sb = new StringBuilder("AC-OVERLAY 1\n");
            if (patch != null)
                sb.Append($"PATCH {patch.Version} {patch.Dll.Length} {patch.Sha}{(patch.Sig != null ? " " + patch.Sig : "")}\n");
            sb.Append(recordLines);
            sb.Append($"END {records.Count}\n");
            manifestBytes = Encoding.ASCII.GetBytes(sb.ToString());
            manifestStamp = stamp;
            return manifestBytes;
        }
    }

    // ---- Which client addresses have run the client patch -------------------------------------------------
    //
    // The patched client asks this endpoint for the manifest (or says hello, when its data comes from a web
    // server) every time the game starts, before the player can log in. An address that did so recently is
    // treated as "patched", and login can require that (see the require_patched_client property). This is an
    // honest-player gate, not authentication: anyone who fetches the manifest by hand is let through, and
    // several players behind one address share one answer.
    //
    // Privacy: this keeps IP addresses and the time they were last seen in patched-clients.txt next to the
    // server, for 24 hours after the last sighting (the file is rewritten at most every 30 seconds and entries
    // older than that are dropped). Nothing else is recorded and nothing leaves the server.

    /// <summary>How long an address stays "patched" after its last manifest request or login. Each successful login
    /// renews it, so a player who keeps reconnecting without restarting the game stays in.</summary>
    private const long PatchedTtlSeconds = 24 * 3600;

    private static readonly ConcurrentDictionary<string, long> patchedClients = new ConcurrentDictionary<string, long>();
    private static long lastSave;
    private static volatile bool dirty;
    private static readonly object saveLock = new object();

    private static string PatchedFile => Path.Combine(AppContext.BaseDirectory, "patched-clients.txt");

    /// <summary>True once the endpoint is listening. The login gate only applies when it is, otherwise nobody could ever pass it.</summary>
    public static bool Running => listener != null;

    /// <summary>Upper bound on remembered addresses, so that a flood of requests cannot grow memory or the file without limit.</summary>
    private const int MaxPatchedClients = 20000;

    // IPv6 customers get a whole /64, so one address is one household however many addresses it rotates through.
    private static string Key(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            Array.Clear(b, 8, 8);
            return new IPAddress(b).ToString() + "/64";
        }

        return ip.ToString();
    }

    private static void TrimPatched()
    {
        if (patchedClients.Count <= MaxPatchedClients)
            return;

        var cutoff = Now - PatchedTtlSeconds;
        foreach (var kv in patchedClients.Where(kv => kv.Value < cutoff).ToList())
            patchedClients.TryRemove(kv.Key, out _);

        if (patchedClients.Count > MaxPatchedClients)
            foreach (var kv in patchedClients.OrderBy(kv => kv.Value).Take(patchedClients.Count - MaxPatchedClients * 9 / 10).ToList())
                patchedClients.TryRemove(kv.Key, out _);
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static void MarkPatched(IPAddress ip)
    {
        if (ip == null)
            return;

        patchedClients[Key(ip)] = Now;
        TrimPatched();
        dirty = true;
        SaveIfDue();
    }

    /// <summary>True if this address fetched from the endpoint within the last day. A hit renews it.</summary>
    public static bool IsPatched(IPAddress ip)
    {
        if (ip == null || !patchedClients.TryGetValue(Key(ip), out var seen) || Now - seen > PatchedTtlSeconds)
            return false;

        patchedClients[Key(ip)] = Now;
        dirty = true;
        SaveIfDue();
        return true;
    }

    private static void LoadPatched()
    {
        try
        {
            if (!File.Exists(PatchedFile))
                return;

            foreach (var line in File.ReadAllLines(PatchedFile))
            {
                var p = line.Split(' ');
                if (p.Length == 2 && patchedClients.Count < MaxPatchedClients && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && Now - t <= PatchedTtlSeconds)
                    patchedClients[p[0]] = t;
            }

            log.Info($"Overlay: {patchedClients.Count} patched client address(es) remembered from the last run");
        }
        catch (Exception ex)
        {
            log.Warn($"Overlay: could not read {PatchedFile}: {ex.Message}");
        }
    }

    // Written at most every 30 seconds, so a restart of the server does not make every patched player restart the game.
    private static void SaveIfDue()
    {
        if (!dirty || Now - Interlocked.Read(ref lastSave) < 30)
            return;

        lock (saveLock)
        {
            if (!dirty)
                return;

            try
            {
                var cutoff = Now - PatchedTtlSeconds;
                var lines = patchedClients.Where(kv => kv.Value >= cutoff).Select(kv => $"{kv.Key} {kv.Value}").ToArray();
                var tmp = PatchedFile + ".tmp";
                File.WriteAllLines(tmp, lines);
                File.Move(tmp, PatchedFile, true);
                dirty = false;
            }
            catch (Exception ex)
            {
                log.Warn($"Overlay: could not save {PatchedFile}: {ex.Message}");
            }

            Interlocked.Exchange(ref lastSave, Now);
        }
    }

    // ---- Start-up ------------------------------------------------------------------------------------------

    private static string exportDir;
    private static Timer exportTimer;
    private static string exportedStamp;

    public static void Start()
    {
        if (!Mod.Settings.OverlayHttpEnabled || listener != null)
            return;

        var port = Mod.Settings.OverlayHttpPort != 0 ? Mod.Settings.OverlayHttpPort : (int)ConfigManager.Config.Server.Network.Port;

        LoadPatched();
        Build();

        if (records.Count == 0)
        {
            log.Info("Overlay: no supplementary records to serve.");
            return;
        }

        try
        {
            // One socket for IPv4 and IPv6; fall back to IPv4 only where IPv6 is not available.
            var l = new TcpListener(IPAddress.IPv6Any, port);
            l.Server.DualMode = true;
            l.Start();
            listener = l;
        }
        catch
        {
            var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            listener = l;
        }

        log.Info($"Overlay: serving {records.Count} records on TCP port {port}");

        var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "OverlayHttp" };
        thread.Start();

        exportDir = string.IsNullOrWhiteSpace(Mod.Settings.OverlayExportDirectory) ? null : Settings.ResolveDirectory(Mod.Settings.OverlayExportDirectory);
        if (!string.IsNullOrWhiteSpace(exportDir))
        {
            Export();
            // The manifest carries the PATCH line, so a new client patch release has to reach the exported files too.
            exportTimer = new Timer(_ => { if ((GetPatch()?.Stamp ?? "") != exportedStamp) Export(); }, null, 60000, 60000);
        }
    }

    private static void Build()
    {
        var sb = new StringBuilder();

        foreach (var db in new DatDatabase[] { DatManager.CellDat, DatManager.PortalDat })
        {
            if (db == null || !DatMerge.Merged.TryGetValue(db, out var info))
                continue;

            foreach (var id in info.Ids.OrderBy(i => i))
            {
                if (!db.AllFiles.TryGetValue(id, out var file) || records.ContainsKey(id.ToString("X8")))
                    continue;

                var flags = DatMerge.Flags.TryGetValue(file, out var box) ? box.Value : 0u;

                if ((flags & 1) != 0)
                {
                    log.Warn($"Overlay: skipping {id:X8}, stored compressed");
                    continue;
                }

                var bytes = db.GetReaderForFile(id)?.Buffer;
                if (bytes == null)
                    continue;

                var version = (ushort)Math.Max(1, (int)(flags >> 16));
                var body = new byte[8 + bytes.Length];
                BitConverter.GetBytes((ushort)0).CopyTo(body, 0);
                BitConverter.GetBytes(version).CopyTo(body, 2);
                BitConverter.GetBytes(file.Iteration).CopyTo(body, 4);
                bytes.CopyTo(body, 8);

                records[id.ToString("X8")] = body;
                // The hash covers exactly what /ac-overlay/rec/<id> sends (the 8-byte header and the record), so a
                // client can tell a damaged download or a stale cache file from the real thing.
                sb.Append($"{id:X8} {version} {file.Iteration} {bytes.Length} {Sha256Hex(body)}\n");
            }
        }

        recordLines = sb.ToString();
    }

    // Writes manifest, rec/<ID> and patch to OverlayExportDirectory so a web server can serve them as they are.
    private static void Export()
    {
        try
        {
            var recDir = Path.Combine(exportDir, "rec");
            Directory.CreateDirectory(recDir);

            foreach (var kv in records)
            {
                var path = Path.Combine(recDir, kv.Key.ToUpperInvariant());
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length != kv.Value.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(kv.Value))
                    File.WriteAllBytes(path, kv.Value);
            }

            foreach (var stale in Directory.GetFiles(recDir).Where(f => !records.ContainsKey(Path.GetFileName(f))))
                File.Delete(stale);

            var patch = GetPatch();
            var patchPath = Path.Combine(exportDir, "patch");
            if (patch != null) File.WriteAllBytes(patchPath, patch.Dll);
            else if (File.Exists(patchPath)) File.Delete(patchPath);

            // The manifest goes last and is replaced in one step, so a client never sees a manifest that lists files that are not there yet.
            var manifestPath = Path.Combine(exportDir, "manifest");
            File.WriteAllBytes(manifestPath + ".tmp", Manifest());
            File.Move(manifestPath + ".tmp", manifestPath, true);

            exportedStamp = patch?.Stamp ?? "";
            log.Info($"Overlay: exported {records.Count} records{(patch != null ? $" and client patch v{patch.Version}" : "")} to {exportDir}");
        }
        catch (Exception ex)
        {
            log.Error($"Overlay: export to {exportDir} failed: {ex.Message}");
        }
    }

    // ---- Serving ---------------------------------------------------------------------------------------------

    private const int MaxConnections = 64;
    private const int MaxConnectionsPerAddress = 8;
    private const int RequestSeconds = 30;      // a request that takes longer than this in total is dropped

    private static int activeConnections;
    private static readonly ConcurrentDictionary<string, int> activePerAddress = new ConcurrentDictionary<string, int>();

    private static void AcceptLoop()
    {
        while (true)
        {
            try
            {
                var client = listener.AcceptTcpClient();
                var address = client.Client.RemoteEndPoint is IPEndPoint ep ? Key(ep.Address) : "?";

                var roomGlobal = Interlocked.Increment(ref activeConnections) <= MaxConnections;
                if (!roomGlobal)
                {
                    Interlocked.Decrement(ref activeConnections);
                    client.Dispose();       // busy: the client tries again
                    continue;
                }

                if (activePerAddress.AddOrUpdate(address, 1, (_, n) => n + 1) > MaxConnectionsPerAddress)
                {
                    Release(address);
                    client.Dispose();
                    continue;
                }

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Handle(client); }
                    finally { Release(address); }
                });
            }
            catch (Exception ex)
            {
                log.Error($"Overlay accept failed: {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }

    private static void Release(string address)
    {
        Interlocked.Decrement(ref activeConnections);
        activePerAddress.AddOrUpdate(address, 0, (_, n) => Math.Max(0, n - 1));
    }

    private static void Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                var clock = Stopwatch.StartNew();
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 5000;
                var stream = client.GetStream();

                // Only the request line matters; never read more than 2 KB of it, and not for longer than 5 seconds.
                var buf = new byte[2048];
                var have = 0;
                while (have < buf.Length && clock.Elapsed.TotalSeconds < 5 && Array.IndexOf(buf, (byte)'\n', 0, have) < 0)
                {
                    var n = stream.Read(buf, have, buf.Length - have);
                    if (n <= 0)
                        break;
                    have += n;
                }

                var line = Encoding.ASCII.GetString(buf, 0, have);
                var end = line.IndexOf('\n');
                if (end >= 0) line = line.Substring(0, end);
                var parts = line.Trim().Split(' ');

                byte[] body = null;
                var counts = false;     // does this request show that the client carries the patch?

                if (parts.Length >= 2 && parts[0] == "GET")
                {
                    var path = parts[1];
                    if (path == "/ac-overlay/manifest")
                    {
                        body = Manifest();
                        counts = true;
                    }
                    else if (path == "/ac-overlay/hello")
                    {
                        body = Encoding.ASCII.GetBytes("OK\n");
                        counts = true;
                    }
                    else if (path == "/ac-overlay/patch")
                        body = GetPatch()?.Dll;
                    else if (path.StartsWith("/ac-overlay/rec/", StringComparison.Ordinal) && records.TryGetValue(path.Substring(16), out var rec))
                        body = rec;
                }

                if (counts && client.Client.RemoteEndPoint is IPEndPoint remote)
                    MarkPatched(remote.Address);

                var head = body == null
                    ? "HTTP/1.0 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : $"HTTP/1.0 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";

                var headBytes = Encoding.ASCII.GetBytes(head);
                stream.Write(headBytes, 0, headBytes.Length);

                // In chunks, so a client that reads very slowly cannot hold the connection for longer than RequestSeconds.
                for (var offset = 0; body != null && offset < body.Length; offset += 32 * 1024)
                {
                    if (clock.Elapsed.TotalSeconds > RequestSeconds)
                        break;
                    stream.Write(body, offset, Math.Min(32 * 1024, body.Length - offset));
                }
            }
            catch
            {
                // A client that goes away mid-request is not our problem.
            }
        }
    }

    /// <summary>Stops listening (mod unload or server shutdown).</summary>
    public static void Stop()
    {
        try { listener?.Stop(); } catch { }
        listener = null;
        exportTimer?.Dispose();
        exportTimer = null;
    }

    private sealed class LogShim
    {
        public void Info(string message) => ModManager.Log(message);
        public void Warn(string message) => ModManager.Log(message, ModManager.LogLevel.Warn);
        public void Error(string message) => ModManager.Log(message, ModManager.LogLevel.Error);
    }
}
