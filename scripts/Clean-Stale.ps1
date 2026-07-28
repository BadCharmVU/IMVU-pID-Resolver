# Removes stale build clutter. Safe anytime.
# KEEPS:
#   bin\Release\net8.0-windows\IMVUpIDResolver.exe   (daily local test)
#   release\IMVUpIDResolver-v*.zip                    (shipped release packages)
#   source, scripts, obj\ (rebuild ok)
$ErrorActionPreference = "Continue"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$removed = @()

function Remove-IfExists([string]$path) {
    if (-not (Test-Path $path)) { return }
    try {
        Remove-Item $path -Recurse -Force -ErrorAction Stop
        $script:removed += $path
        Write-Host "  removed $path"
    } catch {
        Write-Warning "Could not remove $path : $_"
    }
}

Write-Host "==> Cleaning stale folders under $root"
Write-Host "    KEEP: bin\Release\net8.0-windows\  (daily test)"
Write-Host "    KEEP: release\IMVUpIDResolver-v*.zip"
Write-Host ""

# Debug builds
Remove-IfExists (Join-Path $root "bin\Debug")

# RID publish under bin (dotnet publish -r win-x64) -- not the daily test path
Remove-IfExists (Join-Path $root "bin\Release\net8.0-windows\win-x64")

# publish / scratch folders
Get-ChildItem $root -Directory -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Name -eq "publish" -or
        $_.Name -match '^publish\.' -or
        $_.Name -match '^release-' -or
        $_.Name -eq "_cfl" -or
        $_.Name -eq "_harness"
    } |
    ForEach-Object { Remove-IfExists $_.FullName }

# Root temp / probe noise
foreach ($f in @(
    "publish-log.txt", "build-log.txt", "build-err.txt", "build-out.txt",
    "ship-log.txt", "_tree_75482360.html"
)) {
    Remove-IfExists (Join-Path $root $f)
}

Get-ChildItem $root -File -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Name -match '^_probe' -or
        $_.Name -match '^_tree_' -or
        ($_.Extension -in '.cfl', '.chkn')
    } |
    ForEach-Object { Remove-IfExists $_.FullName }

# release\: keep only versioned zip/exe packages
if (Test-Path (Join-Path $root "release")) {
    Get-ChildItem (Join-Path $root "release") -File -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Name -notmatch '^IMVUpIDResolver-v.+\.zip$' -and
            $_.Name -notmatch '^IMVUpIDResolver-v.+\.exe$'
        } |
        ForEach-Object { Remove-IfExists $_.FullName }
}

Write-Host ""
Write-Host ("==> Done. Removed {0} path(s)." -f $removed.Count)
Write-Host "Daily test exe:"
$exe = Join-Path $root "bin\Release\net8.0-windows\IMVUpIDResolver.exe"
if (Test-Path $exe) {
    Write-Host "  $exe"
} else {
    Write-Host "  (missing - run: dotnet build -c Release)"
}
Write-Host "Release packages:"
$rel = Join-Path $root "release"
if (Test-Path $rel) {
    $packs = Get-ChildItem $rel -Filter "IMVUpIDResolver-v*" -ErrorAction SilentlyContinue
    if ($packs) {
        foreach ($p in $packs) {
            Write-Host ("  {0}  ({1:N0} bytes)" -f $p.FullName, $p.Length)
        }
    } else {
        Write-Host "  (none)"
    }
} else {
    Write-Host "  (none)"
}
