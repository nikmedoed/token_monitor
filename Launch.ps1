[CmdletBinding()]
param([switch]$Startup)

$ErrorActionPreference = 'Stop'
$buildPath = Join-Path $PSScriptRoot 'bin\launcher-build'
$runPath = Join-Path $PSScriptRoot 'bin\launcher-run'
$runExe = Join-Path $runPath 'TokenMonitor.exe'
$installedExe = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Codex Live Monitor\TokenMonitor.exe'
$powerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$env:CODEX_LIVE_MONITOR_STARTUP = '"{0}" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{1}" -Startup' -f $powerShell, $PSCommandPath

$launchLock = [System.Threading.Mutex]::new($false, 'Local\CodexLiveMonitor.Launch')
try {
    try { $null = $launchLock.WaitOne() }
    catch [System.Threading.AbandonedMutexException] { }

    $buildLog = dotnet build (Join-Path $PSScriptRoot 'TokenMonitor.csproj') -c Release -o $buildPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($buildLog -join [Environment]::NewLine) }

    $buildFiles = Get-ChildItem -LiteralPath $buildPath -Recurse -File
    $changed = $false
    foreach ($file in $buildFiles) {
        $target = Join-Path $runPath $file.FullName.Substring($buildPath.Length + 1)
        if (!(Test-Path -LiteralPath $target) -or
            (Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            $changed = $true
            break
        }
    }

    Get-Process TokenMonitor -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq [System.Diagnostics.Process]::GetCurrentProcess().SessionId -and
        ($_.Path -eq $installedExe -or ($changed -and $_.Path -eq $runExe))
    } | ForEach-Object {
        Stop-Process -InputObject $_
        $_.WaitForExit()
    }

    if ($changed) {
        New-Item -ItemType Directory -Path $runPath -Force | Out-Null
        Get-ChildItem -LiteralPath $buildPath | Copy-Item -Destination $runPath -Recurse -Force
    }

    $launchArgument = if ($Startup) { '--startup' } else { '--requests' }
    Start-Process -FilePath $runExe -WorkingDirectory $PSScriptRoot -ArgumentList $launchArgument
}
catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Codex Live Monitor')
    exit 1
}
finally {
    $launchLock.ReleaseMutex()
    $launchLock.Dispose()
}
