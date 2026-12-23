param([switch]$Web, [string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $root 'native\build-tools.ps1')
$buildTools = Get-PhraseNowBuildTools -CompilerPath $CompilerPath
$options = @($buildTools.Options)
& $buildTools.Builder (Join-Path $PSScriptRoot 'Setup.csproj') /nologo /verbosity:minimal /p:UseSharedCompilation=false /p:RunChecks=true @options
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$runner = Join-Path $root '.local\setup\PhraseNow.SetupChecks.exe'
if ($Web) {
    & $runner $root --web
} else {
    & $runner $root
}
exit $LASTEXITCODE
