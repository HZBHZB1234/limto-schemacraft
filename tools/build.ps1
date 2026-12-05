# Build and verify everything: core, plugin, tests.
#
#   powershell -File tools\build.ps1              # build + test
#   powershell -File tools\build.ps1 -SkipTest    # build only
#   powershell -File tools\build.ps1 -ServerRoot D:\path\to\portablelethe\server\src
#
# No solution file on purpose: adding one makes dotnet pull the host's own projects (and
# their absolute PortableLethe\core paths) into this repo's build graph.

[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$ServerRoot = "",
    [switch]$SkipTest
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$extra = @()
if ($ServerRoot) { $extra += "-p:OpenLetheServerRoot=$ServerRoot" }

function Invoke-Step([string]$label, [scriptblock]$action) {
    Write-Host ""
    Write-Host "== $label"
    & $action
    if ($LASTEXITCODE -ne 0) { throw "$label failed ($LASTEXITCODE)" }
}

Invoke-Step "build Core" {
    dotnet build (Join-Path $repo "src\LimtoSchemaCraft.Core\LimtoSchemaCraft.Core.csproj") -c $Configuration -v q @extra
}

Invoke-Step "build Plugin" {
    dotnet build (Join-Path $repo "src\LimtoSchemaCraft.Plugin\LimtoSchemaCraft.Plugin.csproj") -c $Configuration -v q @extra
}

if (-not $SkipTest) {
    Invoke-Step "test" {
        dotnet test (Join-Path $repo "tests\LimtoSchemaCraft.Tests\LimtoSchemaCraft.Tests.csproj") --nologo -v q @extra
    }
}

Invoke-Step "pack" {
    $packArgs = @("-NoProfile", "-File", (Join-Path $repo "tools\pack.ps1"), "-Configuration", $Configuration)
    if ($ServerRoot) { $packArgs += @("-OpenLetheServerRoot", $ServerRoot) }
    powershell @packArgs
}

Write-Host ""
Write-Host "done."
