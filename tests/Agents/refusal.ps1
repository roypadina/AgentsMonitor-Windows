#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$check = Join-Path $PSScriptRoot 'agents.ps1'
$pwsh = Join-Path $PSHOME ($IsWindows ? 'pwsh.exe' : 'pwsh')
$scratch = Join-Path ([IO.Path]::GetTempPath()) "refusal $([Guid]::NewGuid().ToString('N'))"

function Expect-Refusal([string]$Script, [hashtable]$Variables, [string]$Reason) {
    $start = [Diagnostics.ProcessStartInfo]::new($pwsh)
    $start.WorkingDirectory = $scratch
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.Environment['PATH'] = $scratch
    $start.Environment['NO_COLOR'] = '1'
    foreach ($name in 'CI', 'AGENTSMONITOR_HOME') { [void]$start.Environment.Remove($name) }
    foreach ($name in $Variables.Keys) { $start.Environment[$name] = $Variables[$name] }
    foreach ($arg in '-NoProfile', '-NonInteractive', '-Command', $Script) { $start.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $out = $process.StandardOutput.ReadToEndAsync()
        $err = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) { $process.Kill($true); throw 'The refusal test timed out.' }
        $answer = $out.Result + $err.Result
        if ($process.ExitCode -eq 0 -or $answer -notmatch "(?s)REFUSED:.*$Reason") {
            throw "Expected refusal about '$Reason', got exit $($process.ExitCode): $answer"
        }
        Write-Output "ok: refuses $Reason"
    } finally { $process.Dispose() }
}

$null = [IO.Directory]::CreateDirectory($scratch)
try {
    $escaped = $check.Replace("'", "''")
    if (!$IsWindows) {
        Expect-Refusal "& '$escaped' -OutsideCi" @{ CI = 'true'; AGENTSMONITOR_HOME = $scratch } 'only on Windows'
        return
    }

    Expect-Refusal "& '$escaped'" @{ AGENTSMONITOR_HOME = $scratch } 'use CI'
    Expect-Refusal "& '$escaped' -OutsideCi" @{} 'AGENTSMONITOR_HOME'
    Expect-Refusal "& '$escaped'" @{ CI = 'true'; AGENTSMONITOR_HOME = [IO.Path]::GetTempPath() } 'AGENTSMONITOR_HOME'
    Expect-Refusal "& '$escaped'" @{ CI = 'true'; AGENTSMONITOR_HOME = $env:SystemRoot } 'AGENTSMONITOR_HOME'

    $target = [IO.Directory]::CreateDirectory((Join-Path $scratch 'target')).FullName
    $junction = (New-Item -ItemType Junction -Path (Join-Path $scratch 'junction') -Target $target).FullName
    Expect-Refusal "& '$escaped'" @{ CI = 'true'; AGENTSMONITOR_HOME = $junction } 'junctions'
    Remove-Item -LiteralPath $junction -Force

    # Test the process launcher too, when the script's top-level guard has not run.
    $onlyLauncher = @"
`$ast = [Management.Automation.Language.Parser]::ParseFile('$escaped', [ref]`$null, [ref]`$null)
foreach (`$f in `$ast.FindAll({ param(`$n) `$n -is [Management.Automation.Language.FunctionDefinitionAst] }, `$false)) {
    . ([scriptblock]::Create(`$f.Extent.Text))
}
Invoke-Checked 'must-not-run.exe' @()
"@
    Expect-Refusal $onlyLauncher @{ CI = 'true' } 'AGENTSMONITOR_HOME'
} finally {
    Remove-Item -LiteralPath $scratch -Force -Recurse
}
