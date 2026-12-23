param([string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $root 'native\build-tools.ps1')
$buildTools = Get-PhraseNowBuildTools -CompilerPath $CompilerPath
$exe = Join-Path $root '.local\build\PhraseNow.DeliveryChecks.exe'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $exe) | Out-Null
& $buildTools.Compiler /nologo /platform:x64 /langversion:latest /codepage:65001 "/lib:$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF" /r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll,System.Xaml.dll "/out:$exe" (Join-Path $root 'native\WindowsInput.cs') (Join-Path $root 'native\Paste.cs') (Join-Path $PSScriptRoot 'Delivery.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $exe --shortcuts
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $exe
exit $LASTEXITCODE
