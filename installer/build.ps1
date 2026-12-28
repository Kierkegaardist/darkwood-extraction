# Builds the mod and packs it with BepInEx into an installer.
# Needs the .NET 8 SDK, Darkwood with BepInEx 5 (to build against) and Inno Setup 6.
param(
    [string]$Iscc = $env:ISCC,
    [string]$OutDir = "$PSScriptRoot\out",
    [string]$DarkwoodDir,
    [switch]$TestGog
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$loader = 'BepInEx_win_x64_5.4.23.6.zip'
$loaderHash = '6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755'

if (-not $Iscc) { $Iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $Iscc)) { throw "ISCC.exe not found. Install Inno Setup 6 or pass -Iscc." }
$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

$source = Get-Content "$root\src\Extraction.Plugin\Bootstrap\ExtractionPlugin.cs" -Raw
if ($source -notmatch 'PluginVersion = "([\d.]+)"') { throw 'PluginVersion not found' }
$version = $Matches[1]

# PathMap keeps the folder of the build machine out of the files.
$build = @('build', "$root\DarkwoodExtraction.sln", '-c', 'Release', '--no-incremental', '-p:SkipDeploy=true', "-p:PathMap=$root=/_", '-v', 'q', '-nologo')
if ($DarkwoodDir) { $build += "-p:DarkwoodDir=$DarkwoodDir" }
& $dotnet $build
if ($LASTEXITCODE) { throw 'Build failed' }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$stage = "$OutDir\stage"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force "$stage\mod", "$stage\bepinex" | Out-Null
foreach ($name in 'Plugin', 'Domain', 'Persistence') {
    Copy-Item "$root\src\Extraction.Plugin\bin\Release\netstandard2.0\Extraction.$name.dll" "$stage\mod"
}
Copy-Item "$root\content" "$stage\mod" -Recurse

$zip = "$OutDir\$loader"
if (-not (Test-Path $zip)) {
    [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
    Invoke-WebRequest -UseBasicParsing "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/$loader" -OutFile $zip
}
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $loaderHash) { throw "$loader has the wrong checksum" }
Expand-Archive $zip "$stage\bepinex"
# BepInEx is LGPL-2.1.
Invoke-WebRequest -UseBasicParsing 'https://raw.githubusercontent.com/BepInEx/BepInEx/v5.4.23.6/LICENSE' -OutFile "$stage\bepinex\BepInEx\LICENSE.txt"

$arguments = @("/DAppVersion=$version", "/DStage=$stage", "/DOutDir=$OutDir", '/Qp')
if ($TestGog) { $arguments += '/DTestGog' }
& $Iscc $arguments "$PSScriptRoot\DarkwoodExtraction.iss"
if ($LASTEXITCODE) { throw 'Installer failed' }
Get-Item "$OutDir\DarkwoodExtraction-v$version-Setup.exe" | Select-Object FullName, Length
