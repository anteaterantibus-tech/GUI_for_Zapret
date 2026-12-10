param(
    [switch]$NoRelaunch
)

$ErrorActionPreference = "Continue"
$root = Split-Path -Parent $PSScriptRoot
$log = Join-Path $root "rebuild-2x.log"

Start-Transcript -LiteralPath $log -Force | Out-Null

try {
    $patterns = @("ZapretControl-2.*", "ZapretControl")
    $wasRunning = $false
    $procs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $name = $_.ProcessName
        $patterns | Where-Object { $name -like $_ }
    })
    if ($procs.Count -gt 0) {
        $wasRunning = $true
        foreach ($p in $procs) {
            Write-Host ("Closing " + $p.ProcessName + " (" + $p.Id + ")...")
            try {
                $p.Kill()
                [void]$p.WaitForExit(5000)
            } catch {
                Write-Host ("Could not close: " + $_.Exception.Message)
            }
        }
    }
    Start-Sleep -Seconds 2

    Write-Host "=== make-portable ==="
    & (Join-Path $PSScriptRoot "make-portable.ps1")
    $portableCode = $LASTEXITCODE

    if ($portableCode -eq 0) {
        Write-Host "=== make-release ==="
        & (Join-Path $PSScriptRoot "make-release.ps1")
        $releaseCode = $LASTEXITCODE

        if ($releaseCode -eq 0) {
            Write-Host "=== make-setup ==="
            & (Join-Path $PSScriptRoot "make-setup.ps1")
        }
    }

    $exe = Get-ChildItem -LiteralPath (Join-Path $root "release") -Filter "ZapretControl-*-Portable.exe" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if (-not $NoRelaunch -and $wasRunning -and $null -ne $exe) {
        Write-Host ("Relaunching " + $exe.Name + "...")
        Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName
    }
}
catch {
    Write-Host ("ERROR: " + $_.Exception.Message)
}
finally {
    Stop-Transcript | Out-Null
}
