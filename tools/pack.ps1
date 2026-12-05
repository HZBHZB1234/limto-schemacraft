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
Copy-Item (Join-Path $repo "src\LimtoSchemaCraft.Plugin\plugin.json") $OutDir

Write-Host ""
Write-Host "packed: $OutDir"
Get-ChildItem $OutDir | ForEach-Object { "  {0,-34} {1,8:N0} B" -f $_.Name, $_.Length }
Write-Host ""
Write-Host "deploy with:  powershell -File tools\install.ps1 -ServerHome 'path\to\OpenLethe\content\root'"
