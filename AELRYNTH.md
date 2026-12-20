# Aelrynth server: what is different here

This is [ACRealms.WorldServer](https://github.com/ACRealms/ACRealms.WorldServer) 2.1.5 (a fork of ACEmulator) as used to
run the Aelrynth server. It is licensed under the GNU Affero General Public License v3, like the upstream project (see
`LICENSE`).

**The server source is unchanged from upstream.** `Source/`, `Content/` and `LICENSE` are byte-for-byte upstream commit
`6ad5438` ("v2.1.5"). Everything Aelrynth adds is a [Harmony](https://github.com/pardeike/Harmony) mod or a build step, so
updating ACRealms means merging upstream and rebuilding.

## What is added

- `Mods/src/Aelrynth.Overlay` - the custom-DAT support:
  - merges supplementary `client_*.dat` files into the DATs while the server opens them, and keeps reporting the retail DAT
    iterations (`SupplementChangesIterations: false`) so unpatched retail clients can still connect;
  - serves the added records over HTTP on the game port, or writes them as static files (`OverlayExportDirectory`), plus a
    signed offer of a newer client patch, so a patched retail client can show them without a second set of DATs;
  - optional login gate (`RequirePatchedClient`, `/overlay gate on|off`): only clients that fetched the overlay may log in;
  - house tables for the custom mansion.
- `Mods/src/Aeshnidae.FairPlay` - account and household rules (character cap, flags for linked trades and handovers, VPN
  logins, login history).
- `Aelrynth/Build-Aelrynth.ps1` - builds a copy of the committed source on .NET 10 (target framework changed, one type name
  qualified for `System.Threading.Lock`), swaps in the net10 build of Harmony 2.4.2 (2.3.3, which ships with the server,
  cannot patch methods on .NET 10), and builds the mods. See `Aelrynth/README.md`.

The client side is a separate project, under the MIT licence:
[AcclientDatMerging](https://github.com/tombohar/AcclientDatMerging).
