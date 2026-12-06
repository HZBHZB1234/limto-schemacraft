# Publish this repository to GitHub and cut a release.
#
#   powershell -File tools\publish.ps1 -Repo limto-schemacraft [-Owner <account>]
#                                      [-Private] [-DryRun]
#
# What it does, in order:
#   1. verifies the working tree is clean and the tests are green (skip with -SkipTest)
#   2. builds the deployable plugin + release asset (tools\pack.ps1)
#   3. creates the GitHub repo if it does not exist, sets `origin`, pushes `master`
#   4. tags v<Version> (from Directory.Build.props), pushes the tag
#   5. `gh release create` with the zip + sha256 attached and docs\RELEASE-<tag>.md as notes
#
# -DryRun prints every command and changes nothing (useful when `gh` is not logged in yet).
#
# Requires: git, dotnet, gh (authenticated: `gh auth login`). If GitHub is unreachable
# (a hosts-file block resolves github.com to 127.0.0.1), this script stops at step 3 with
# that error - everything before it is local and repeatable.

[CmdletBinding()]
param(
    [string]$Repo = "limto-schemacraft",
    [string]$Owner = "",
    [switch]$Private,
    [switch]$SkipTest,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    function Invoke-Step([string]$label, [scriptblock]$body) {
        Write-Host ""
        Write-Host "== $label" -ForegroundColor Cyan
        if ($DryRun) { Write-Host "   (dry run)"; return }
        & $body
    }

    $props = Get-Content (Join-Path $repoRoot "Directory.Build.props") -Raw
    if ($props -notmatch '<Version>([^<]+)</Version>') { throw "no <Version> in Directory.Build.props" }
    $version = $Matches[1]
    $tag = "v$version"
    Write-Host "publishing $Repo @ $tag"

    Invoke-Step "working tree clean" {
        $dirty = git status --porcelain
        if ($dirty) { throw "working tree is not clean:`n$dirty" }
    }

    Invoke-Step "tests" {
        if ($SkipTest) { Write-Host "   skipped (-SkipTest)"; return }
        $env:DOTNET_ROLL_FORWARD = "LatestMajor"
        dotnet test (Join-Path $repoRoot "tests\LimtoSchemaCraft.Tests\LimtoSchemaCraft.Tests.csproj") -c Release --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "tests failed ($LASTEXITCODE)" }
    }

    Invoke-Step "build + release asset" {
        & (Join-Path $PSScriptRoot "pack.ps1")
        if ($LASTEXITCODE -ne 0) { throw "pack.ps1 failed ($LASTEXITCODE)" }
    }

    $asset = Join-Path $repoRoot ("artifacts\limto-schemacraft-{0}.zip" -f $version)
    $notes = Join-Path $repoRoot ("docs\RELEASE-{0}.md" -f $tag)

    # Native stderr becomes a terminating error under $ErrorActionPreference = "Stop", and both
    # `gh repo view` and `gh release view` use a non-zero exit to mean "does not exist yet".
    function Test-GhQuiet([scriptblock]$probe) {
        $previous = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        try {
            & $probe *> $null
            return ($LASTEXITCODE -eq 0)
        }
        finally { $ErrorActionPreference = $previous }
    }

    Invoke-Step "GitHub repo + remote" {
        gh auth status | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "gh is not authenticated - run: gh auth login" }
        # `-Owner` is optional: default to whoever gh is logged in as, and always build the
        # OWNER/REPO slug from it (`gh repo view "/repo"` is an argument error).
        $owner = if ($Owner) { $Owner } else { (gh api user --jq .login).Trim() }
        $slug = "$owner/$Repo"
        Write-Host "   repository: $slug"
        if (-not (Test-GhQuiet { gh repo view $slug --json name })) {
            $visibility = if ($Private) { "--private" } else { "--public" }
            gh repo create $slug $visibility --source . --remote origin `
                --description "SchemaCraft (Limtochess) run server plugin for OpenLethe / PortableLethe"
            if ($LASTEXITCODE -ne 0) { throw "gh repo create failed ($LASTEXITCODE)" }
        }
        $remotes = git remote
        if ($remotes -notcontains "origin") {
            git remote add origin "https://github.com/$slug.git"
        }
        git push -u origin HEAD
        if ($LASTEXITCODE -ne 0) { throw "git push failed ($LASTEXITCODE)" }
    }

    Invoke-Step "tag $tag" {
        git rev-parse -q --verify "refs/tags/$tag" | Out-Null
        if ($LASTEXITCODE -eq 0) { Write-Host "   tag already exists" }
        else { git tag -a $tag -m "LimtoSchemaCraft $tag" }
        git push origin $tag
        if ($LASTEXITCODE -ne 0) { throw "git push tag failed ($LASTEXITCODE)" }
    }

    Invoke-Step "release $tag" {
        if (-not (Test-Path $notes)) { throw "missing release notes: $notes" }
        if (Test-GhQuiet { gh release view $tag }) {
            gh release upload $tag $asset ($asset + ".sha256") --clobber
        }
        else {
            gh release create $tag $asset ($asset + ".sha256") --title "LimtoSchemaCraft $tag" --notes-file $notes
        }
        if ($LASTEXITCODE -ne 0) { throw "gh release failed ($LASTEXITCODE)" }
        gh release view $tag --json url --jq .url
    }

    Write-Host ""
    Write-Host "done." -ForegroundColor Green
}
finally {
    Pop-Location
}
