param(
    [string]$ReleaseDir = "",
    [string]$Name = "Zapret Control 2.x",
    [switch]$NoDesktopShortcut
)

$ErrorActionPreference = "Stop"

if ($NoDesktopShortcut) {
    Write-Host "[SKIP] Desktop shortcut disabled"
    exit 0
}

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ReleaseDir)) {
    $ReleaseDir = Join-Path $root "release"
}
$ReleaseDir = (Resolve-Path -LiteralPath $ReleaseDir).Path

$exe = Get-ChildItem -LiteralPath $ReleaseDir -Filter "ZapretControl-*-Portable.exe" -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if ($null -eq $exe) {
    # Older builds used a single versioned exe without the Portable suffix.
    $exe = Get-ChildItem -LiteralPath $ReleaseDir -Filter "ZapretControl-*.exe" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike "*-fx.exe" -and $_.Name -notlike "*Setup*" -and $_.Name -notlike "*Portable*" } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

if ($null -eq $exe) {
    Write-Host "[ERROR] release\ZapretControl-<version>-Portable.exe not found, shortcut skipped." -ForegroundColor Red
    exit 1
}

$desktop = [Environment]::GetFolderPath("Desktop")
$link = Join-Path $desktop "$Name.lnk"

# A separate version-specific .ico makes the desktop icon change immediately:
# Windows may keep the old icon cached for an exe path that did not change.
$majorMatch = [regex]::Match($exe.Name, '^ZapretControl-(?<major>\d+)\.')
$iconFile = if ($majorMatch.Success) {
    Join-Path $ReleaseDir ("ZapretControl-" + $majorMatch.Groups["major"].Value + ".ico")
} else {
    $null
}

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
$shortcut.TargetPath = $exe.FullName
$shortcut.WorkingDirectory = $ReleaseDir
$shortcut.IconLocation = if ($iconFile -and (Test-Path -LiteralPath $iconFile)) { "$iconFile,0" } else { "$($exe.FullName),0" }
$shortcut.Description = "Zapret Control"
$shortcut.Save()

Write-Host "[OK] Desktop shortcut: $link -> $($exe.FullName)"
