param([switch]$Check, [string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $root 'native\build-tools.ps1')
$buildTools = Get-PhraseNowBuildTools -CompilerPath $CompilerPath
$options = @($buildTools.Options)
& (Join-Path $root 'native\build.ps1') -CompilerPath $CompilerPath
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $buildTools.Builder (Join-Path $PSScriptRoot 'Setup.csproj') /nologo /verbosity:minimal /p:UseSharedCompilation=false @options
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$pack = Join-Path $root '.local\setup\Pack.exe'
& $buildTools.Compiler /nologo /platform:x64 /langversion:latest /codepage:65001 /r:System.IO.Compression.dll,System.IO.Compression.FileSystem.dll,System.Net.Http.dll,System.Web.Extensions.dll "/out:$pack" (Join-Path $PSScriptRoot 'Pack.cs') (Join-Path $PSScriptRoot 'Payload.cs') (Join-Path $root 'native\Product.cs') (Join-Path $root 'native\SpeechModels.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $pack $root
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if ($Check) {
    & (Join-Path $PSScriptRoot 'check.ps1') -CompilerPath $CompilerPath
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
