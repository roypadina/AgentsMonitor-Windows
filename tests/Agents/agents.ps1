#Requires -Version 7.2
param([switch]$OutsideCi)

$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)

# Every tool launched by this script goes through this check, including when the functions are run on their own.
function Assert-TestHome {
    if (!$IsWindows) { throw 'REFUSED: this check runs only on Windows.' }
    if ($env:CI -ne 'true' -and !$OutsideCi) { throw 'REFUSED: use CI or pass -OutsideCi on a test PC.' }
    $message = 'REFUSED: AGENTSMONITOR_HOME must be an existing made-up folder below the system temp folder, without links or junctions.'
    if (!$env:AGENTSMONITOR_HOME -or ![IO.Path]::IsPathFullyQualified($env:AGENTSMONITOR_HOME)) { throw $message }
    $madeUp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:AGENTSMONITOR_HOME))
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) + [IO.Path]::DirectorySeparatorChar
    if (!$madeUp.StartsWith($temp, [StringComparison]::OrdinalIgnoreCase) -or ![IO.Directory]::Exists($madeUp)) { throw $message }
    for ($dir = [IO.DirectoryInfo]::new($madeUp); $dir; $dir = $dir.Parent) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw $message }
    }
    foreach ($child in 'home', 'data') {
        if (Get-Item -LiteralPath (Join-Path $madeUp $child) -Force -ErrorAction SilentlyContinue) { throw $message }
    }
    $madeUp
}

# The original guard still applies to every process. Only the new child fixture
# can be passed to the command host and the shells that are talking to it.
function Assert-LiveHome([string]$LiveHome) {
    $root = Assert-TestHome
    if ($LiveHome -cne (Join-Path $scratch 'live') -or (Split-Path $scratch) -cne $root) {
        throw 'REFUSED: the live home must be in this test run.'
    }
    foreach ($path in $scratch, $LiveHome, (Join-Path $LiveHome 'home'), (Join-Path $LiveHome 'data')) {
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if ($item -and (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw 'REFUSED: the live home must contain only folders without links or junctions.'
        }
    }
}

function Start-Checked([string]$Exe, [string[]]$Arguments, [string]$LiveHome) {
    $null = Assert-TestHome
    $start = [Diagnostics.ProcessStartInfo]::new($Exe)
    if ($LiveHome) {
        Assert-LiveHome $LiveHome
        $start.Environment['AGENTSMONITOR_HOME'] = $LiveHome
    }
    $start.WorkingDirectory = $scratch
    $start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Join-Path $scratch 'bundle cache'
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardError = $start.RedirectStandardInput = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = $utf8
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }
    [Diagnostics.Process]::Start($start)
}

function Invoke-Checked([string]$Exe, [string[]]$Arguments, [int]$ExitCode = 0, [string]$LiveHome) {
    $process = Start-Checked $Exe $Arguments $LiveHome
    try {
        $process.StandardInput.Close()
        $out = $process.StandardOutput.ReadToEndAsync()
        $err = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(240000)) { $process.Kill($true); throw 'The test tool timed out.' }
        $answer = @{ Out = $out.GetAwaiter().GetResult(); Err = $err.GetAwaiter().GetResult() }
        if ($process.ExitCode -ne $ExitCode) {
            throw "$Exe returned $($process.ExitCode), expected ${ExitCode}.`n$($answer.Out)`n$($answer.Err)"
        }
        $answer
    } finally { $process.Dispose() }
}

function Find-GitBash {
    $git = (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source
    for ($folder = Split-Path $git; $folder; $folder = Split-Path $folder) {
        $bash = Join-Path $folder 'bin\bash.exe'
        if (Test-Path -LiteralPath $bash -PathType Leaf) { return $bash }
    }
    throw 'Git Bash was not found.'
}

function Invoke-Shell([string]$Shell, [string]$Command, [int]$ExitCode = 0, [string]$LiveHome) {
    switch ($Shell) {
        'cmd' {
            $batch = Join-Path $scratch 'agent-command.cmd'
            [IO.File]::WriteAllText($batch, "@echo off`r`nchcp 65001 >nul`r`n$Command`r`nexit /b %errorlevel%`r`n", [Text.Encoding]::ASCII)
            Invoke-Checked $cmd @('/d', '/c', 'agent-command.cmd') $ExitCode $LiveHome
        }
        'Git Bash' { Invoke-Checked $bash @('--noprofile', '--norc', '-c', $Command) $ExitCode $LiveHome }
        default {
            $body = "[Console]::OutputEncoding = [Text.UTF8Encoding]::new(); $Command; exit `$LASTEXITCODE"
            $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($body))
            Invoke-Checked $shells[$Shell] @('-NoProfile', '-NonInteractive', '-EncodedCommand', $encoded) $ExitCode $LiveHome
        }
    }
}

function Assert-Settings([string]$Shell, [string]$LiveHome, [int]$Poll, [int]$Gap) {
    $pollRead = Invoke-Shell $Shell 'agents-monitor settings get app.pollSeconds --json' 0 $LiveHome
    $gapRead = Invoke-Shell $Shell 'agents-monitor settings get look.cardGap --json' 0 $LiveHome
    if (($pollRead.Out | ConvertFrom-Json).'app.pollSeconds' -ne $Poll -or
        ($gapRead.Out | ConvertFrom-Json).'look.cardGap' -ne $Gap -or $pollRead.Err -or $gapRead.Err) {
        throw "$Shell did not read back poll interval $Poll and card gap $Gap."
    }
}

$fixture = Assert-TestHome
$scratch = Join-Path $fixture "shell checks $([Guid]::NewGuid().ToString('N'))"
$published = Join-Path $scratch 'published app'
$null = [IO.Directory]::CreateDirectory($scratch)
$oldPath = $env:PATH
$server = $null
try {
    $shells = @{
        'Windows PowerShell' = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        'PowerShell 7' = Join-Path $PSHOME 'pwsh.exe'
    }
    $cmd = Join-Path $env:SystemRoot 'System32\cmd.exe'
    $bash = Find-GitBash
    $publish = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\publish.ps1'))
    $null = Invoke-Checked $shells['PowerShell 7'] @('-NoProfile', '-NonInteractive', '-File', $publish, '-Out', $published)
    $bin = Join-Path $published 'bin'
    $files = @(Get-ChildItem -LiteralPath $bin -Force)
    if ($files.Count -ne 1 -or $files[0].Name -cne 'agents-monitor.exe') { throw 'Expected one bundled command.' }
    Write-Output "Published agents-monitor.exe ($($files[0].Length) bytes)"
    $dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
    $headless = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Headless\Headless.csproj'))
    $headlessOutput = Join-Path $scratch 'host'
    $null = Invoke-Checked $dotnet @('build', $headless, '-o', $headlessOutput, '--nologo')
    $live = Join-Path $scratch 'live'
    Assert-LiveHome $live
    $null = [IO.Directory]::CreateDirectory($live)
    $server = Start-Checked $dotnet @((Join-Path $headlessOutput 'AgentsMonitor.Headless.dll'), '--command-host') $live
    $serverErrors = $server.StandardError.ReadToEndAsync()
    $ready = $server.StandardOutput.ReadLineAsync()
    if (!$ready.Wait(60000) -or $ready.Result -cne 'ready') {
        if ($server.HasExited) { throw "Command host failed: $($serverErrors.GetAwaiter().GetResult())" }
        throw 'Command host did not become ready.'
    }
    $env:PATH = "$bin;$(Split-Path $cmd);$env:SystemRoot"
    [IO.File]::WriteAllText((Join-Path $scratch 'example export.json'), 'fixture', $utf8)
    $cardGap = 0
    foreach ($shell in 'Windows PowerShell', 'PowerShell 7', 'cmd', 'Git Bash') {
        $cardGap++
        $version = Invoke-Shell $shell 'agents-monitor --version'
        if ($version.Out -notmatch '^agents-monitor \d+\.' -or $version.Err) { throw "$shell returned the wrong version." }

        $help = Invoke-Shell $shell 'agents-monitor --help'
        $default = Invoke-Shell $shell 'agents-monitor'
        if ($help.Out -notmatch '^Usage: agents-monitor' -or $help.Out -cne $default.Out -or $help.Err) { throw "$shell returned the wrong help." }

        $usage = Invoke-Shell $shell 'agents-monitor unknown-verb --json' 2
        if ($usage.Out -or ($usage.Err | ConvertFrom-Json).error.code -ne 'usage') { throw "$shell returned the wrong usage answer." }

        $refused = Invoke-Shell $shell 'agents-monitor settings export "example export.json" --json' 1 $live
        if ($refused.Out -or ($refused.Err | ConvertFrom-Json).error.code -cne 'failed') { throw "$shell returned the wrong export refusal." }
        $missing = Invoke-Shell $shell 'agents-monitor settings import "missing input.json" --yes --json' 2 $live
        if ($missing.Out -or ($missing.Err | ConvertFrom-Json).error.code -cne 'usage') { throw "$shell returned the wrong import refusal." }

        $closed = Invoke-Shell $shell 'agents-monitor status --json' 3
        if ($closed.Out -or ($closed.Err | ConvertFrom-Json).error.message -cne 'Open Agents Monitor once and try again.') {
            throw "$shell returned the wrong closed answer."
        }
        $status = Invoke-Shell $shell 'agents-monitor status' 0 $live
        if ($status.Out -notmatch '^Agents Monitor is running\.' -or $status.Err) { throw "$shell returned the wrong live status." }
        $room = Invoke-Shell $shell 'agents-monitor room --json' 0 $live
        if (($room.Out | ConvertFrom-Json).usable[0].roomPercent -ne 72 -or $room.Err) { throw "$shell returned the wrong room." }

        $changedGap = $cardGap + 7
        $null = Invoke-Checked (Join-Path $bin 'agents-monitor.exe') @('settings', 'set', 'app.pollSeconds', '180') 0 $live
        $set = Invoke-Shell $shell "agents-monitor settings set app.pollSeconds 60 look.cardGap $cardGap --json" 0 $live
        Assert-Settings $shell $live 60 $cardGap
        if ($set.Err) { throw "$shell wrote an error when setting preferences." }
        $protected = Invoke-Shell $shell 'agents-monitor settings set alerts.warningPercent 1 --json' 1 $live
        if ($protected.Out -or ($protected.Err | ConvertFrom-Json).error.code -cne 'protected') { throw "$shell missed the protected refusal." }

        $portable = "portable $shell.json"
        $null = Invoke-Shell $shell "agents-monitor settings export `"$portable`"" 0 $live
        if (!(Test-Path -LiteralPath (Join-Path $scratch $portable) -PathType Leaf)) { throw "$shell did not write the export." }
        $null = Invoke-Shell $shell "agents-monitor settings set app.pollSeconds 180 look.cardGap $changedGap" 0 $live
        Assert-Settings $shell $live 180 $changedGap
        $imported = Invoke-Shell $shell "agents-monitor settings import `"$portable`" --yes --json" 0 $live
        $change = ($imported.Out | ConvertFrom-Json).changes | Where-Object key -CEQ 'app.pollSeconds'
        if ($change.old -ne 180 -or $change.new -ne 60 -or $imported.Err) { throw "$shell did not report the import." }
        Assert-Settings $shell $live 60 $cardGap
        $null = Assert-TestHome
        Write-Output "ok: $shell runs live readers, edits, protected refusals, export and import"
    }
    $server.StandardInput.Close()
    if (!$server.WaitForExit(15000)) { throw 'The command host did not stop.' }
    if ($server.ExitCode -ne 0) { throw "Command host failed: $($serverErrors.GetAwaiter().GetResult())" }
    $saved = Invoke-Shell 'PowerShell 7' 'agents-monitor status --json' 0 $live
    $status = $saved.Out | ConvertFrom-Json
    if ($saved.Err -or $status.running -cne $false -or $status.polling.everySeconds -ne 60) {
        throw 'The stopped command host did not leave a readable status with the imported poll interval.'
    }
    Write-Output 'ok: status reads saved state after the command host stops'
} finally {
    if ($server) {
        try {
            $server.StandardInput.Close()
            if (!$server.WaitForExit(15000)) { $server.Kill($true) }
        } finally { $server.Dispose() }
    }
    $env:PATH = $oldPath
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
