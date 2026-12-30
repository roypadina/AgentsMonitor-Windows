#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?\z')][string]$Version,
    [Parameter(Mandatory)][string]$Out,
    [string[]]$Properties = @()
)

$ErrorActionPreference = 'Stop'
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
# Setup would pick up files left by an earlier build.
if ([IO.Directory]::Exists($Out) -and (Get-ChildItem -LiteralPath $Out -Force | Select-Object -First 1)) {
    throw "The output folder must be empty: $Out"
}

$work = Join-Path $Out ".publish-$([Guid]::NewGuid().ToString('N'))"
$build = @('-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:DebugType=None', '-p:DebugSymbols=false',
    '--artifacts-path', $work)
if ($Version) { $build += "-p:Version=$Version" }

Push-Location $PSScriptRoot
try {
    dotnet publish src/App/App.csproj @build @Properties -p:PublishSingleFile=false -o $Out
    if ($LASTEXITCODE -ne 0) { throw 'App publish failed.' }

    $bin = Join-Path $Out 'bin'
    # Core has reflection-based serializers used by the app. Check trimming at link time for the CLI's reachable code.
    dotnet publish src/Cli/Cli.csproj @build @Properties -p:PublishSingleFile=true -p:PublishTrimmed=true `
        -p:EnableTrimAnalyzer=false -p:IncludeNativeLibrariesForSelfExtract=true -o $bin
    if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed.' }
    $command = @(Get-ChildItem -LiteralPath $bin -Force)
    if ($command.Count -ne 1 -or $command[0].PSIsContainer -or $command[0].Name -cne 'agents-monitor.exe') {
        throw 'The bin folder must contain only agents-monitor.exe.'
    }
} finally {
    Pop-Location
    if ([IO.Directory]::Exists($work)) { [IO.Directory]::Delete($work, $true) }
}

Get-ChildItem -LiteralPath $Out -Filter '*.pdb' -File -Recurse | Remove-Item -Force
