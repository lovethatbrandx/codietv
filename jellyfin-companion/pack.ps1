# pack.ps1 - build, test, and pack the Jellyfin plugin artifact (WAVE3-SPIKE "The artifact").
#
# Usage:   powershell -NoProfile -ExecutionPolicy Bypass -File pack.ps1
# Output:  dist\CodieCompanion-<version>.zip  (+ the staged dist\CodieCompanion\ folder)
#
# Enforces the runbook's claim "the build fails before the zip exists" (WAVE3-SPIKE):
# the existing zip is deleted FIRST and only re-created after BOTH gates pass.
#   Gate 1: dotnet build Codie.Companion.sln   - non-zero exit => no zip.
#   Gate 2: dotnet test  Codie.Companion.sln   - any failing test => no zip. This is
#           where SpikeContractTests pins the GUID across all five copies and the
#           embed markers; a drifted copy dies here, before any zip exists.
# A staging failure (missing build output) also produces no zip.
#
# Deterministic structure: the zip always contains exactly the six entries
#   CodieCompanion\Jellyfin.Plugin.CodieCompanion.dll
#   CodieCompanion\Codie.Companion.Core.dll
#   CodieCompanion\Codie.Code27.dll
#   CodieCompanion\Codie.Companion.Capture.dll
#   CodieCompanion\Codie.Companion.Reactions.dll
#   CodieCompanion\meta.json
# staged from THIS run's build output (src\Jellyfin.Plugin.CodieCompanion\bin\Debug\net8.0)
# - never from a previous run. Timestamps may differ run to run; the entry set and
# layout never do. The script verifies the written zip and fails (removing it) if the
# layout or the meta.json GUID does not match.

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$sln      = Join-Path $repoRoot 'Codie.Companion.sln'
$dist     = Join-Path $repoRoot 'dist'
$stage    = Join-Path $dist 'CodieCompanion'
$csproj   = Join-Path $repoRoot 'src\Jellyfin.Plugin.CodieCompanion\Jellyfin.Plugin.CodieCompanion.csproj'
$outDir   = Join-Path $repoRoot 'src\Jellyfin.Plugin.CodieCompanion\bin\Debug\net8.0'

$payload = @(
    'Jellyfin.Plugin.CodieCompanion.dll',
    'Codie.Companion.Core.dll',
    'Codie.Code27.dll',
    'Codie.Companion.Capture.dll',
    'Codie.Companion.Reactions.dll',
    'meta.json'
)

function Fail([string]$Message) {
    Write-Host "pack: $Message" -ForegroundColor Red
    exit 1
}

# --- Artifact name from the csproj, so the zip can never silently diverge --------
[xml]$proj = Get-Content $csproj -Raw
$version = @($proj.Project.PropertyGroup.AssemblyVersion) | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { Fail "no <AssemblyVersion> found in $csproj" }
$pluginGuid = @($proj.Project.PropertyGroup.PluginGuid) | Where-Object { $_ } | Select-Object -First 1
if (-not $pluginGuid) { Fail "no <PluginGuid> found in $csproj" }
$zip = Join-Path $dist "CodieCompanion-$version.zip"

# --- Gate 0: nothing stale survives a failed pack --------------------------------
# Remove the zip BEFORE building: a failing build/test leaves no artifact at all,
# which is what makes "the build fails before the zip exists" true.
if (Test-Path $zip)   { Remove-Item $zip -Force }
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

# --- Gate 1: build ----------------------------------------------------------------
Write-Host "pack: dotnet build Codie.Companion.sln"
dotnet build $sln --nologo
if ($LASTEXITCODE -ne 0) { Fail "BUILD FAILED (exit $LASTEXITCODE) - no zip produced." }

# --- Gate 2: tests ----------------------------------------------------------------
Write-Host "pack: dotnet test Codie.Companion.sln"
dotnet test $sln --nologo
if ($LASTEXITCODE -ne 0) { Fail "TESTS FAILED (exit $LASTEXITCODE) - no zip produced." }

# --- Stage from THIS run's build output -------------------------------------------
New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($f in $payload) {
    $src = Join-Path $outDir $f
    if (-not (Test-Path $src)) { Fail "missing build output $src - no zip produced." }
    Copy-Item $src (Join-Path $stage $f) -Force
}

# Staged meta.json must carry the csproj's GUID (the runbook pins it).
$stagedMeta = Get-Content (Join-Path $stage 'meta.json') -Raw | ConvertFrom-Json
if ($stagedMeta.guid -ne $pluginGuid) {
    Fail "staged meta.json guid '$($stagedMeta.guid)' != csproj PluginGuid '$pluginGuid' - no zip produced."
}

# --- Zip: exactly one CodieCompanion\ root folder, six entries --------------------
Compress-Archive -Path $stage -DestinationPath $zip -Force

# --- Verify what was actually written ---------------------------------------------
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
try {
    $actual = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') } | Sort-Object)
}
finally {
    $archive.Dispose()
}
$expected = @($payload | ForEach-Object { "CodieCompanion/$_" } | Sort-Object)
$diff = Compare-Object $expected $actual
if ($diff) {
    Remove-Item $zip -Force
    Fail "zip layout mismatch (expected 6 entries under CodieCompanion\): $(($actual) -join ', ') - zip removed."
}

Write-Host "pack: OK -> $zip" -ForegroundColor Green
$actual | ForEach-Object { Write-Host "pack:   $_" }
