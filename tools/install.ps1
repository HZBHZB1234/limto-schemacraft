# Copy the packed plugin into an OpenLethe server tree.
#
#   powershell -File tools\install.ps1 -ServerHome "E:\...\PortableLethe\LimbusPrivate\server"
#
# The host loads plugins/<id>/plugin.json + the assembly before Build() and maps the routes
# after Build(), so a restart of the server process is all that is needed.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ServerHome,
    [string]$PluginDir,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $PluginDir) { $PluginDir = Join-Path $repo "artifacts\plugin" }

if (-not (Test-Path $PluginDir)) { throw "packed plugin not found at $PluginDir (run tools\pack.ps1 first)" }
if (-not (Test-Path $ServerHome)) { throw "server home not found: $ServerHome" }

$target = Join-Path $ServerHome "plugins\limto-schemacraft"
Write-Host "source : $PluginDir"
Write-Host "target : $target"

if ($DryRun) {
    Write-Host "(dry run: nothing written)"
    exit 0
}

New-Item -ItemType Directory -Force -Path $target | Out-Null
Get-ChildItem $PluginDir -File | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $target $_.Name) -Force
    Write-Host ("  installed {0}" -f $_.Name)
}

Write-Host ""
Write-Host "Restart the OpenLethe server process to load the plugin."
Write-Host "Check <ServerHome>\logs\plugins\limto-schemacraft.log for 'endpoints mapped'."
