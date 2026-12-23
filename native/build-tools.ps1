function Get-PhraseNowBuildTools {
    param([string]$CompilerPath)

    if ($CompilerPath) {
        $compiler = Get-Item -LiteralPath $CompilerPath -ErrorAction Stop
        if ($compiler.PSIsContainer -or $compiler.Name -ne 'csc.exe') {
            throw 'CompilerPath must point to a .NET Framework Roslyn csc.exe.'
        }
        $builder = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
        $options = @("/p:CscToolPath=$($compiler.DirectoryName)", '/p:CscToolExe=csc.exe')
    } else {
        $locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (!(Test-Path -LiteralPath $locator)) {
            throw 'Install Visual Studio Build Tools with MSBuild and the C# compiler, or provide -CompilerPath.'
        }
        $vs = & $locator -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
        if (!$vs) { throw 'Install Visual Studio Build Tools with MSBuild and the C# compiler.' }
        $builder = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
        $compiler = Get-Item -LiteralPath (Join-Path $vs 'MSBuild\Current\Bin\Roslyn\csc.exe') -ErrorAction Stop
        $options = @()
    }
    if (!(Test-Path -LiteralPath $builder)) { throw "MSBuild is missing: $builder" }
    [PSCustomObject]@{ Builder = $builder; Compiler = $compiler.FullName; Options = $options }
}
