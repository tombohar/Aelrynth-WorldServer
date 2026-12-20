# Aelrynth on top of ACRealms

The server source in this repository is **upstream ACRealms.WorldServer, unmodified**. Everything Aelrynth adds is a
Harmony mod under `Mods/src` or a build step in this folder, so updating ACRealms is: merge upstream, run the build script.

## Build

```powershell
.\Aelrynth\Build-Aelrynth.ps1 -Out C:\path\to\server
```

This builds a copy of the committed source on .NET 10 and then every mod into `<Out>\Mods\`. It needs the .NET 10 SDK.
Three things happen that are not source changes (see the comments in the script):

1. the build copy's target framework is changed from `net8.0` to `net10.0`;
2. one type name is qualified in `AdminCommands.cs` (`compat/net10-lock.patch`; .NET 9 added `System.Threading.Lock`);
3. Harmony 2.3.3, which upstream references, cannot patch methods on .NET 10, so `0Harmony.dll` is replaced by the
   `net10.0` build of Harmony 2.4.2. The mods refuse to start (with a clear log line) if they find the old one.

## Mods (`Mods/src`)

| Mod | What it does |
|---|---|
| `Aelrynth.Overlay` | Merges supplementary DATs over the retail DATs while the server opens them, serves the merged records to clients carrying the [client patch](https://github.com/tombohar/AcclientDatMerging), optionally requires that patch to log in, and adds the mansion's house tables. `/overlay` shows its state. |
| `Aeshnidae.FairPlay` | Per-household limits and flags: characters per account, accounts per address, online per address, Marketplace rule, same-address allegiance, linked trades and handovers. `/fairplay` shows its state. |

Copy `<Out>\Mods\<mod>` into the server's `ModsDirectory`. Each mod writes its own `Settings.json` on first start
(from `Settings.default.json`). Mods load before the server opens its DATs, which is what lets `Aelrynth.Overlay` merge them.

## Never commit

`logins.jsonl` (FairPlay's login history holds player IP addresses), `patched-clients.txt`, a real `Settings.json`
with exemptions, downloaded VPN lists, and anything under `Mods/build`.
