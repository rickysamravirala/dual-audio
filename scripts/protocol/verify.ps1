<#
.SYNOPSIS
Verifies shared-protocol schemas, docs, and test-vector integrity (drift check).

.DESCRIPTION
Checks:
  - required schema/doc/vector files exist
  - manifest references existing files
  - protoc can compile schemas (if protoc is available)
  - JSON fixtures are parseable and contain expected message/version markers
  - basic proto contract markers are present (package/version/feature flags)

Exit code 0 = pass, 1 = fail.

Examples:
  ./scripts/protocol/verify.ps1
  ./scripts/protocol/verify.ps1 -Protoc "C:\tools\protoc\bin\protoc.exe"
#>
[CmdletBinding()]
param(
  [string]$Protoc = "protoc",
  [switch]$SkipProtoc
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
$schemaDir = Join-Path $repoRoot "shared-protocol/schemas"
$docsDir = Join-Path $repoRoot "shared-protocol/docs"
$vectorsDir = Join-Path $repoRoot "shared-protocol/test-vectors"
$manifestPath = Join-Path $vectorsDir "manifest.json"

$failures = New-Object System.Collections.Generic.List[string]
function Fail([string]$Message) { $script:failures.Add($Message); Write-Host "[FAIL] $Message" -ForegroundColor Red }
function Pass([string]$Message) { Write-Host "[PASS] $Message" -ForegroundColor Green }
function Info([string]$Message) { Write-Host "[INFO] $Message" -ForegroundColor Cyan }

$requiredSchemas = @("discovery.proto","control.proto","clock_sync.proto","audio.proto")
$requiredDocs = @("transport.md","clock-sync.md","latency-budget.md","security.md")
$requiredRoot = @("shared-protocol/versioning.md")

foreach ($f in $requiredRoot) {
  $p = Join-Path $repoRoot $f
  if (Test-Path $p) { Pass "Found $f" } else { Fail "Missing required file: $f" }
}
foreach ($f in $requiredSchemas) {
  $p = Join-Path $schemaDir $f
  if (Test-Path $p) { Pass "Found schema $f" } else { Fail "Missing schema: shared-protocol/schemas/$f" }
}
foreach ($f in $requiredDocs) {
  $p = Join-Path $docsDir $f
  if (Test-Path $p) { Pass "Found doc $f" } else { Fail "Missing doc: shared-protocol/docs/$f" }
}

# Proto contract markers (simple drift guard).
$discovery = Get-Content (Join-Path $schemaDir "discovery.proto") -Raw
$control = Get-Content (Join-Path $schemaDir "control.proto") -Raw
$clock = Get-Content (Join-Path $schemaDir "clock_sync.proto") -Raw
$audio = Get-Content (Join-Path $schemaDir "audio.proto") -Raw

foreach ($pair in @(
  @{Name="discovery.proto"; Text=$discovery; Pattern="message ProtocolVersion"},
  @{Name="discovery.proto"; Text=$discovery; Pattern="enum FeatureFlag"},
  @{Name="control.proto"; Text=$control; Pattern="message StartStream"},
  @{Name="control.proto"; Text=$control; Pattern="message LatencyCalibrationRequest"},
  @{Name="clock_sync.proto"; Text=$clock; Pattern="message ClockPong"},
  @{Name="audio.proto"; Text=$audio; Pattern="uint64 sequence"},
  @{Name="audio.proto"; Text=$audio; Pattern="AUDIO_CODEC_OPUS"}
)) {
  if ($pair.Text.Contains($pair.Pattern)) { Pass "$($pair.Name) contains '$($pair.Pattern)'" }
  else { Fail "$($pair.Name) missing expected marker '$($pair.Pattern)'" }
}

# Manifest + fixture JSON checks.
if (-not (Test-Path $manifestPath)) {
  Fail "Missing test-vector manifest: shared-protocol/test-vectors/manifest.json"
} else {
  Pass "Found test-vector manifest"
  try {
    $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.version -ne "1.2.3") { Fail "Manifest version must be 1.2.3 (found '$($manifest.version)')" } else { Pass "Manifest version is 1.2.3" }
    foreach ($v in $manifest.vectors) {
      $p = Join-Path $repoRoot ("shared-protocol/" + $v.file)
      if (!(Test-Path $p)) { Fail "Manifest references missing file: $($v.file)"; continue }
      try {
        $json = Get-Content $p -Raw | ConvertFrom-Json
        $raw = Get-Content $p -Raw
        if ($raw -notmatch '"major"\s*:\s*1') { Fail "Fixture $($v.name) missing version major=1 marker" }
        if ($raw -notmatch '"minor"\s*:\s*2') { Fail "Fixture $($v.name) missing version minor=2 marker" }
        Pass "Fixture parses: $($v.name) ($($v.file))"
      } catch {
        Fail "Fixture JSON parse failed: $($v.file): $($_.Exception.Message)"
      }
    }
  } catch {
    Fail "Manifest JSON parse failed: $($_.Exception.Message)"
  }
}

# protoc compile check.
$schemas = @(Get-ChildItem -Path $schemaDir -Filter *.proto -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -ExpandProperty FullName)
if ($SkipProtoc) {
  Info "Skipping protoc compile check (-SkipProtoc)."
} elseif ($schemas.Count -eq 0) {
  Fail "No schemas found for protoc compile check."
} else {
  $protocCmd = Get-Command $Protoc -ErrorAction SilentlyContinue
  if (-not $protocCmd) {
    Fail "protoc not found ('$Protoc'). Install protoc or run with -SkipProtoc."
  } else {
    $tmp = Join-Path $env:TEMP ("dualaudio-proto-verify-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    try {
      & $protocCmd.Source --proto_path="$schemaDir" --descriptor_set_out="$tmp/descriptor.pb" @schemas
      if ($LASTEXITCODE -eq 0) { Pass "protoc compiled schemas successfully" }
      else { Fail "protoc compile failed (exit $LASTEXITCODE)" }
    } catch {
      Fail "protoc compile threw: $($_.Exception.Message)"
    } finally {
      Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
    }
  }
}

if ($failures.Count -gt 0) {
  Write-Host "`nProtocol verify FAILED ($($failures.Count) issue(s))." -ForegroundColor Red
  exit 1
}

Write-Host "`nProtocol verify PASSED." -ForegroundColor Green
exit 0
