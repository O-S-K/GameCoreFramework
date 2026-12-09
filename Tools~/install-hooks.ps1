param(
    [string]$TargetRepo = "."
)

$ErrorActionPreference = "Stop"
$repoPath = (Resolve-Path $TargetRepo).Path
$hooksDir = Join-Path $repoPath ".git\hooks"

if (-not (Test-Path $hooksDir)) {
    Write-Error "No .git\hooks directory found at $repoPath. Initialize Git first."
    exit 1
}

$srcHook = Join-Path $PSScriptRoot "pre-commit"
$dstHook = Join-Path $hooksDir "pre-commit"
Copy-Item -Path $srcHook -Destination $dstHook -Force
Write-Host "[GameCore] Installed pre-commit architecture guard at: $dstHook" -ForegroundColor Green
