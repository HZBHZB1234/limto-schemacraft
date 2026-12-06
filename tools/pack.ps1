# Build the deployable plugin folder: artifacts\plugin\
#
#   powershell -File tools\pack.ps1 [-Configuration Release]
#
# Only three files are copied on purpose. The plugin project also references the host's
# OpenLethe.Packets / .Resources / .Server assemblies, and the build copies those into its
# output  shipping them would put a SECOND copy of each into the plugin's
# AssemblyLoadContext alongside the host's, which is exactly the duplicate-type hazard the
# loader's "return null for host assemblies" rule exists to avoid.

[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OpenLetheServerRoot = "",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $repo "artifacts\plugin" }

$pluginProject = Join-Path $repo "src\LimtoSchemaCraft.Plugin\LimtoSchemaCraft.Plugin.csproj"
$args = @("build", $pluginProject, "-c", $Configuration, "-v", "q")
if ($OpenLetheServerRoot) { $args += "-p:OpenLetheServerRoot=$OpenLetheServerRoot" }

Write-Host "building plugin ($Configuration)..."
& dotnet @args
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$bin = Join-Path $repo "src\LimtoSchemaCraft.Plugin\bin\$Configuration\net9.0"
$required = @(
    "OpenLethe.LimtoSchemaCraft.dll",
    "LimtoSchemaCraft.Core.dll"
)
foreach ($file in $required) {
    if (-not (Test-Path (Join-Path $bin $file))) { throw "missing build output: $file" }
}

if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

foreach ($file in $required) { Copy-Item (Join-Path $bin $file) $OutDir }

# Release asset: one zip the player can drop into <server home>\plugins\, plus its hash so a
# download can be checked. The version comes from Directory.Build.props so the tag, the
# assembly versions and the asset name can never drift apart.
$props = Get-Content (Join-Path $repo "Directory.Build.props") -Raw
$version = if ($props -match '<Version>([^<]+)</Version>') { $Matches[1] } else { "0.0.0" }
$asset = Join-Path $repo ("artifacts\limto-schemacraft-{0}.zip" -f $version)
if (Test-Path $asset) { Remove-Item $asset -Force }
Compress-Archive -Path (Join-Path $OutDir "*") -DestinationPath $asset
$hash = (Get-FileHash $asset -Algorithm SHA256).Hash
Set-Content -Path ($asset + ".sha256") -Value ("{0}  {1}" -f $hash.ToLowerInvariant(),
    (Split-Path -Leaf $asset)) -Encoding ascii

Write-Host ""
Write-Host "packed: $OutDir"
Get-ChildItem $OutDir | ForEach-Object { "  {0,-34} {1,8:N0} B" -f $_.Name, $_.Length }
Write-Host ("release asset: {0} ({1:N0} B)" -f (Split-Path -Leaf $asset), (Get-Item $asset).Length)
Write-Host ("sha256:        {0}" -f $hash.ToLowerInvariant())
Write-Host ""
Write-Host "deploy with:  powershell -File tools\install.ps1 -ServerHome 'path\to\OpenLethe\content\root'"
