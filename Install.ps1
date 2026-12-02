[CmdletBinding()]
param(
    [switch]$FromSource,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = "win-$(([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()).ToLowerInvariant())"
)

$ErrorActionPreference = 'Stop'
$publishPath = Join-Path $PSScriptRoot "bin\publish\$Runtime"
$installPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Codex Live Monitor'
$exeName = 'TokenMonitor.exe'
$installedExe = Join-Path $installPath $exeName
$powerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$launchScript = Join-Path $PSScriptRoot 'Launch.ps1'
$launchArguments = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}"' -f $launchScript
$sourceStartup = '"{0}" {1} -Startup' -f $powerShell, $launchArguments
$installedStartup = '"{0}" --startup' -f $installedExe

if (!$FromSource -and (Get-Process TokenMonitor -ErrorAction SilentlyContinue | Where-Object Path -EQ $installedExe)) {
    throw 'Exit Codex Live Monitor from its tray menu before reinstalling.'
}

if (!$FromSource) {
    dotnet publish (Join-Path $PSScriptRoot 'TokenMonitor.csproj') -c Release -r $Runtime `
        --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -o $publishPath
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    New-Item -ItemType Directory -Path $installPath -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $publishPath $exeName) -Destination $installedExe -Force
}

$programs = [Environment]::GetFolderPath('Programs')
$shortcutPath = Join-Path $programs 'Codex Live Monitor.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
if ($FromSource) {
    $shortcut.TargetPath = $powerShell
    $shortcut.Arguments = $launchArguments
    $shortcut.WorkingDirectory = $PSScriptRoot
    $shortcut.IconLocation = "$(Join-Path $PSScriptRoot 'TokenMonitor.ico'),0"
    $shortcut.WindowStyle = 7
} else {
    $shortcut.TargetPath = $installedExe
    $shortcut.Arguments = '--requests'
    $shortcut.WorkingDirectory = $installPath
    $shortcut.IconLocation = "$installedExe,0"
    $shortcut.WindowStyle = 1
}
$shortcut.Description = 'Open Codex Live Monitor'
$shortcut.Save()

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startup = Get-ItemPropertyValue -Path $runKey -Name CodexLiveMonitor -ErrorAction SilentlyContinue
if ($startup -in @($sourceStartup, $installedStartup)) {
    $startup = if ($FromSource) { $sourceStartup } else { $installedStartup }
    Set-ItemProperty -Path $runKey -Name CodexLiveMonitor -Value $startup
}

if ($FromSource) { Write-Output "Configured launch from $PSScriptRoot" }
else { Write-Output "Installed $installedExe" }
Write-Output "Start menu shortcut: $shortcutPath"
