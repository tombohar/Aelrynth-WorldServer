<#
.SYNOPSIS
  Builds the ACRealms server unchanged, on .NET 10, plus the Aelrynth mods.

.DESCRIPTION
  This repository's server source is upstream ACRealms.WorldServer, byte for byte. Everything Aelrynth adds
  lives in Mods\ (Harmony mods) and this folder. Updating ACRealms is: merge upstream, run this script.

  Three things happen here that are not source changes:
    1. The build runs on a copy of the committed source (build\src-net10) in which the target framework is
       changed from net8.0 to net10.0. The working tree is never modified.
    2. compat\net10-lock.patch is applied to that copy. It qualifies one type name that became ambiguous
       when .NET 9 added System.Threading.Lock.
    3. Harmony 2.3.3 (the version upstream references) cannot patch methods on .NET 10, so the net10.0 build
       of Harmony 2.4.2 is copied over 0Harmony.dll in the output.

.PARAMETER Out
  Where the finished server goes. The mods are built into <Out>\Mods\ ready to be the server's ModsDirectory.
#>
param(
  [string]$Out = (Join-Path $PSScriptRoot '..\build\server'),
  [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Out  = [IO.Path]::GetFullPath($Out)

# dotnet picks its SDK from the global.json above the working directory. Aelrynth\global.json pins .NET 10, so the
# build runs from this folder and the repository root needs no file of its own.
Push-Location $PSScriptRoot
try {
  $dirty = git -C $repo status --porcelain --untracked-files=no
  if ($dirty) { throw "Tracked files are modified. The server source must stay identical to upstream:`n$dirty" }

  # Build from a copy, so the working tree is never touched: export the committed source, point it at .NET 10,
  # apply the compat patch, build.
  $src = Join-Path $repo 'build\src-net10'
  if (Test-Path $src) { Remove-Item $src -Recurse -Force }
  New-Item -ItemType Directory $src | Out-Null
  git -C $repo archive HEAD Source Content LICENSE | tar -x -C $src
  if ($LASTEXITCODE) { throw 'could not export the source' }

  Get-ChildItem (Join-Path $src 'Source') -Recurse -Filter *.csproj | ForEach-Object {
    $text = [IO.File]::ReadAllText($_.FullName)
    [IO.File]::WriteAllText($_.FullName, $text.Replace('<TargetFramework>net8.0</TargetFramework>', '<TargetFramework>net10.0</TargetFramework>'))
  }

  # compat\net10-lock.patch, applied as an exact text replacement (git apply refuses to patch inside another repository).
  $admin = Join-Path $src 'Source\ACE.Server\Command\Handlers\AdminCommands.cs'
  $adminText = [IO.File]::ReadAllText($admin)
  $fixed = $adminText.Replace('if (wo is Lock @lock)', 'if (wo is ACE.Server.WorldObjects.Lock @lock)')
  if ($fixed -eq $adminText) { throw 'compat fix does not apply (upstream changed AdminCommands.cs?)' }
  [IO.File]::WriteAllText($admin, $fixed)

  $server = Join-Path $src 'Source\ACE.Server\ACE.Server.csproj'
  dotnet restore $server
  if ($LASTEXITCODE) { throw 'server restore failed' }
  dotnet build $server -c $Configuration -p:Platform=x64 --no-restore -o $Out
  if ($LASTEXITCODE) { throw 'server build failed' }

  $harmony = Join-Path $env:USERPROFILE '.nuget\packages\lib.harmony\2.4.2\lib\net10.0\0Harmony.dll'
  if (-not (Test-Path $harmony)) {
    dotnet restore (Join-Path $repo 'Mods\src\Aeshnidae.FairPlay\Aeshnidae.FairPlay.csproj') -p:AcePath=$Out
  }
  Copy-Item $harmony (Join-Path $Out '0Harmony.dll') -Force

  foreach ($proj in Get-ChildItem (Join-Path $repo 'Mods\src') -Recurse -Filter *.csproj) {
    dotnet build $proj.FullName -c Release -p:AcePath=$Out -p:ModsOutput="$Out\Mods\"
    if ($LASTEXITCODE) { throw "mod build failed: $($proj.Name)" }
  }
  Write-Host "Built to $Out"
} finally { Pop-Location }
