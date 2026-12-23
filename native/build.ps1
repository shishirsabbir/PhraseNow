param([switch]$Check, [string]$CompilerPath)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'build-tools.ps1')
$buildTools = Get-PhraseNowBuildTools -CompilerPath $CompilerPath
$options = @($buildTools.Options)
& $buildTools.Builder (Join-Path $PSScriptRoot 'PhraseNow.csproj') /nologo /verbosity:minimal /p:UseSharedCompilation=false "/p:RunChecks=$Check" @options
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if ($Check) {
    & (Join-Path $PSScriptRoot '..\.local\build\PhraseNow.Checks.exe')
    exit $LASTEXITCODE
}
