<#
.SYNOPSIS
Generates C# and Java/Kotlin protobuf bindings from shared-protocol schemas.

.DESCRIPTION
Source of truth: shared-protocol/schemas/*.proto
Outputs (default):
  - shared-protocol/generated/csharp
  - shared-protocol/generated/java

Requires: protoc on PATH (or pass -Protoc).

Examples:
  ./scripts/protocol/generate.ps1
  ./scripts/protocol/generate.ps1 -Protoc "C:\tools\protoc\bin\protoc.exe" -CSharpOut windows-app/src/DualAudio.Windows.Protocol/Generated -JavaOut android-app/core/protocol/src/main/java
#>
[CmdletBinding()]
param(
  [string]$Protoc = "protoc",
  [string]$CSharpOut = "shared-protocol/generated/csharp",
  [string]$JavaOut = "shared-protocol/generated/java",
  [string]$KotlinOut = "",
  [switch]$Clean
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
$schemaDir = Join-Path $repoRoot "shared-protocol/schemas"
$schemas = @(Get-ChildItem -Path $schemaDir -Filter *.proto | Sort-Object Name | Select-Object -ExpandProperty FullName)

if ($schemas.Count -eq 0) { throw "No .proto files found in $schemaDir" }

$protocCmd = Get-Command $Protoc -ErrorAction SilentlyContinue
if (-not $protocCmd) {
  throw "protoc not found ('$Protoc'). Install Protocol Buffers compiler and ensure it is on PATH, or pass -Protoc <path>."
}

function Ensure-Dir([string]$Path) {
  if ($Clean -and (Test-Path $Path)) { Remove-Item -Recurse -Force $Path }
  New-Item -ItemType Directory -Force -Path $Path | Out-Null
}

$csharpPath = Join-Path $repoRoot $CSharpOut
$javaPath = Join-Path $repoRoot $JavaOut
Ensure-Dir $csharpPath
Ensure-Dir $javaPath

Write-Host "Using protoc: $($protocCmd.Source)" -ForegroundColor Cyan
& $protocCmd.Source --version

Write-Host "Generating C# bindings -> $csharpPath" -ForegroundColor Cyan
& $protocCmd.Source --proto_path="$schemaDir" --csharp_out="$csharpPath" --csharp_opt=file_extension=.g.cs @schemas
if ($LASTEXITCODE -ne 0) { throw "protoc C# generation failed (exit $LASTEXITCODE)" }

Write-Host "Generating Java bindings -> $javaPath" -ForegroundColor Cyan
& $protocCmd.Source --proto_path="$schemaDir" --java_out="$javaPath" @schemas
if ($LASTEXITCODE -ne 0) { throw "protoc Java generation failed (exit $LASTEXITCODE)" }

if ($KotlinOut -and $KotlinOut.Trim().Length -gt 0) {
  $kotlinPath = Join-Path $repoRoot $KotlinOut
  Ensure-Dir $kotlinPath
  Write-Host "Generating Kotlin bindings -> $kotlinPath" -ForegroundColor Cyan
  & $protocCmd.Source --proto_path="$schemaDir" --kotlin_out="$kotlinPath" @schemas
  if ($LASTEXITCODE -ne 0) { throw "protoc Kotlin generation failed (exit $LASTEXITCODE). Ensure protoc has Kotlin plugin/support." }
}

Write-Host "Protocol binding generation complete." -ForegroundColor Green
