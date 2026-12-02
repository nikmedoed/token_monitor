[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime,
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version = '0.0.0',
    [string]$Compiler = (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root "bin\package-publish\$Runtime"
$packages = Join-Path $root 'bin\packages'
$name = "TokenMonitor-v$Version-$Runtime"
$architecture = if ($Runtime -eq 'win-arm64') { 'arm64' } else { 'x64compatible' }

if (!(Test-Path -LiteralPath $Compiler -PathType Leaf)) {
    throw "Inno Setup compiler not found: $Compiler"
}

dotnet publish (Join-Path $root 'TokenMonitor.csproj') -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None `
    "-p:Version=$Version" -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }

$exe = Join-Path $publish 'TokenMonitor.exe'
New-Item -ItemType Directory -Path $packages -Force | Out-Null
Compress-Archive -LiteralPath $exe -DestinationPath (Join-Path $packages "$name-portable.zip") -Force
& $Compiler "/DAppVersion=$Version" "/DAppArchitecture=$architecture" "/DAppBinary=$exe" `
    "/O$packages" "/F$name-setup" (Join-Path $PSScriptRoot 'TokenMonitor.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed: $LASTEXITCODE" }
