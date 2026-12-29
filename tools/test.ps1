# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
# -Filter: dotnet test filter expression for chunked runs; ANDed with the default category exclusions.
# A chunked run skips the baseline comparison (its total is intentionally smaller).
# Pass 2 always runs Category=Activation tests on the hidden desktop with OPENTURZX_ALLOW_ACTIVATION=1.
# -Hidden: opt-in isolated hidden Win32 desktop (default is the normal desktop; OffscreenGuard hooks keep windows off-screen).
# -ParkDesktop: sets OPENTURZX_PARK_DESKTOP=1 so test windows are moved to a 2nd virtual desktop (unverified prep; needs Win+Ctrl+D first).
# -Screenshots: only Category=Screenshots tests (with -Filter), always hidden desktop, PNGs to -ShotDir; no Activation pass, no baseline check.
# -TimeoutSec: run timeout (0 = 3600 unfiltered, 900 with -Filter). -HangTimeout: dotnet blame-hang timeout (default 3m).
param([string]$Filter = '', [switch]$Hidden, [switch]$ParkDesktop, [switch]$Screenshots, [string]$ShotDir = '', [int]$TimeoutSec = 0, [string]$HangTimeout = '3m')
$root = Split-Path $PSScriptRoot -Parent
$log = Join-Path $root ('work\test_last_' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
# per-run folder under work\blame: blame-crash sequence files and dumps persist across runs
$trxDir = Join-Path $root ('work\blame\run-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
if (Test-Path $trxDir) { Remove-Item $trxDir -Recurse -Force }
$sln = Join-Path $root 'OpenTurzx.sln'
& dotnet build $sln -nologo --disable-build-servers -m:1 2>&1 | Out-File $log -Encoding utf8
if ($LASTEXITCODE -ne 0 -and (Select-String -Path $log -Pattern 'BG1002|RG1000|CS2001' -Quiet)) {
    Write-Output "WPF obj flake: cleaning src/OpenTurzx.App/obj and retrying"
    & dotnet build-server shutdown 2>&1 | Out-Null
    Remove-Item (Join-Path $root 'src\OpenTurzx.App\obj') -Recurse -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    & dotnet build $sln -nologo --disable-build-servers -m:1 2>&1 | Out-File $log -Encoding utf8
}
if ($LASTEXITCODE -ne 0) {
    $errs = @(Select-String -Path $log -Pattern 'error ' | ForEach-Object { $_.Line.Trim() } | Select-Object -Unique)
    Write-Output ("BUILD FAILED ({0} errors)" -f $errs.Count)
    $errs | Select-Object -First 5 | ForEach-Object { Write-Output ($_.Substring(0, [Math]::Min(160, $_.Length))) }
    Write-Output "Log: $log"
    exit 2
}
# Clear env vars that would leak real corpus/GPU/sample/release paths into the test run
foreach ($v in 'TURZX_THEME_CORPUS','OPENTURZX_USER_SAMPLES','OPENTURZX_REAL_GPU','OPENTURZX_SCREENSHOT_DIR','OPENTURZX_RELEASE_DIR','OPENTURZX_WITH_SYMBOLS') { [Environment]::SetEnvironmentVariable($v, $null, 'Process') }
# Release category tests the artefacts of tools\publish.ps1 (same version source as publish.ps1)
$relVer = [regex]::Match((Get-Content (Join-Path $root 'Directory.Build.props') -Raw), '<Version>\s*([^<\s]+)\s*</Version>')
$env:OPENTURZX_RELEASE_DIR = Join-Path $root ('builds\release\OpenTURZX-{0}-win-x64' -f $(if ($relVer.Success) { $relVer.Groups[1].Value } else { '0.1.0' }))
# Default: normal desktop (test windows are forced off-screen by OffscreenGuard; OnScreenWindowProbe fails the run on any leak).
# -Hidden: isolated hidden Win32 desktop (Run-HiddenDesktop.ps1).
# stdout is not inherited there, so cmd redirects dotnet output to the log. Exit 124 = timeout, 125 = launch failed.
Remove-Item Env:OPENTURZX_ALLOW_ACTIVATION -ErrorAction SilentlyContinue
if ($ParkDesktop) { $env:OPENTURZX_PARK_DESKTOP = '1' }
if ($Screenshots) {
    if (-not $ShotDir) { $ShotDir = Join-Path $root 'work\owm-look\shots' }
    New-Item -ItemType Directory -Force $ShotDir | Out-Null
    $env:OPENTURZX_SCREENSHOT_DIR = $ShotDir
    $Hidden = [switch]$true
}
$probeLog = Join-Path $trxDir 'window-probe.log'
$env:OPENTURZX_WINDOW_PROBE_LOG = $probeLog
$catFilter = if ($Filter) { "($Filter)&" } else { "" }
if ($TimeoutSec -le 0) { $TimeoutSec = $(if ($Filter) { 900 } else { 3600 }) }
# Hang/crash dumps are huge: drop the "In" copies and all dumps older than the 2 newest run-* folders.
function Remove-OldDumps {
    param([string]$BlameDir)
    if (-not (Test-Path -LiteralPath $BlameDir)) { return }
    $top = [IO.Path]::GetFullPath($BlameDir).TrimEnd('\') + '\'
    $keep = @(Get-ChildItem -LiteralPath $top -Directory -Filter 'run-*' | Sort-Object Name -Descending | Select-Object -First 2 -ExpandProperty Name)
    foreach ($dump in Get-ChildItem -LiteralPath $top -Recurse -File -Filter '*.dmp') {
        $full = [IO.Path]::GetFullPath($dump.FullName)
        if (-not $full.StartsWith($top, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $dirs = @($full.Substring($top.Length).Split('\') | Select-Object -SkipLast 1)
        $oldRun = $dirs.Count -gt 0 -and $dirs[0] -like 'run-*' -and $keep -notcontains $dirs[0]
        if ($dirs -notcontains 'In' -and -not $oldRun) { continue }
        try { Remove-Item -LiteralPath $full -Force -ErrorAction Stop }
        catch { Write-Output "WARNING: could not delete dump: $full" }
    }
}
Remove-OldDumps -BlameDir (Join-Path $root 'work\blame')
# command goes through a .cmd file so '|' and '&' in -Filter survive the hidden-desktop argument passing
$cmdFile = Join-Path $root 'work\test_run.cmd'
$runCmd = "dotnet test $sln --no-build -nologo --disable-build-servers --blame-hang-timeout $HangTimeout --blame-hang-dump-type mini --blame-crash --blame-crash-dump-type mini --logger trx --logger `"console;verbosity=normal`" --filter `"${catFilter}$(if ($Screenshots) {'Category=Screenshots'} else {'Category!=Screenshots&Category!=Perf&Category!=Activation'})`" --results-directory $trxDir > $log 2>&1"
Set-Content -LiteralPath $cmdFile -Value "@echo off`r`n$runCmd" -Encoding ascii
$runArgs = "/d /c `"$cmdFile`""
# live progress (work\test_progress.json): detached helper, ends with finished=true when this process exits
Start-Process pwsh -WindowStyle Hidden -ArgumentList (@('-NoProfile','-File',(Join-Path $PSScriptRoot 'test-progress.ps1'),'-ParentPid',$PID,'-Out',(Join-Path $root 'work\test_progress.json'),'-Log1',$log,'-Log2',(Join-Path $root 'work\test_run_act.log'),'-BlameDir',(Join-Path $root 'work\blame'),'-Current',$trxDir,'-Baseline',[int](Get-Content (Join-Path $PSScriptRoot 'test-baseline.txt'))[0]) + $(if ($Filter -or $Screenshots) { @('-Filtered') } else { @() }))
if ($Hidden) {
    & pwsh -NoProfile -File 'X:\Claude\00-tools\Run-HiddenDesktop.ps1' -FilePath 'cmd.exe' -ArgumentList:$runArgs -TimeoutSec $TimeoutSec | Write-Output
} else {
    $proc = Start-Process cmd.exe -ArgumentList $runArgs -WindowStyle Hidden -PassThru
    if (-not $proc.WaitForExit($TimeoutSec * 1000)) { & taskkill /F /T /PID $proc.Id | Out-Null; exit 124 }
    $proc.WaitForExit()
    $global:LASTEXITCODE = $proc.ExitCode
}
$code = $LASTEXITCODE
if ($code -eq 124 -or $code -eq 125) { Write-Output "HIDDEN DESKTOP RUN FAILED (exit $code)"; exit $code }
# Pass 1 counts (printed before pass 2 so each pass has its own Total line)
function Get-TrxSum {
    $r = @(0, 0, 0, 0)
    Get-ChildItem $trxDir -Filter *.trx -ErrorAction SilentlyContinue | ForEach-Object {
        $c = ([xml](Get-Content -LiteralPath $_.FullName -Raw)).TestRun.ResultSummary.Counters
        $r[0] += [int]$c.total; $r[1] += [int]$c.passed; $r[2] += [int]$c.failed; $r[3] += [int]$c.total - [int]$c.executed
    }
    $r
}
$one = Get-TrxSum
Write-Output ("Pass1: Total: {0}  Passed: {1}  Failed: {2}  Skipped: {3} (exit {4})" -f $one[0], $one[1], $one[2], $one[3], $code)
if ($Screenshots) {
    Write-Output ("SCREENSHOT RUN: Total: {0}  Passed: {1}  Failed: {2}  Skipped: {3}; shots in {4}" -f $one[0], $one[1], $one[2], $one[3], $ShotDir)
    if ($one[0] -eq 0) { Write-Output "NO SCREENSHOT TESTS RAN"; exit 6 }
    exit $code
}
# Pass 2: Category=Activation tests, always on the hidden desktop, env var only inside this cmd process (see OffscreenGuard).
$logAct = Join-Path $root 'work\test_run_act.log'
$cmdAct = Join-Path $root 'work\test_run_act.cmd'
$actCmd = "dotnet test $sln --no-build -nologo --disable-build-servers --blame-hang-timeout 120s --blame-hang-dump-type mini --logger trx --logger `"console;verbosity=normal`" --filter `"${catFilter}Category=Activation`" --results-directory $trxDir > $logAct 2>&1"
Set-Content -LiteralPath $cmdAct -Value "@echo off`r`nset OPENTURZX_ALLOW_ACTIVATION=1`r`n$actCmd" -Encoding ascii
& pwsh -NoProfile -File 'X:\Claude\00-tools\Run-HiddenDesktop.ps1' -FilePath 'cmd.exe' -ArgumentList:"/d /c `"$cmdAct`"" -TimeoutSec 300 | Write-Output
$code2 = $LASTEXITCODE
Remove-OldDumps -BlameDir (Join-Path $root 'work\blame')
if ($code2 -eq 124 -or $code2 -eq 125) { Write-Output "ACTIVATION PASS FAILED (exit $code2), log: $logAct"; exit $code2 }
$all = Get-TrxSum
$two = @(($all[0] - $one[0]), ($all[1] - $one[1]), ($all[2] - $one[2]), ($all[3] - $one[3]))
Write-Output ("Pass2 (Activation): Total: {0}  Passed: {1}  Failed: {2}  Skipped: {3} (exit {4})" -f $two[0], $two[1], $two[2], $two[3], $code2)
if ($code -eq 0) { $code = $code2 }
if (Test-Path $probeLog) {
    $leak = @(Get-Content -LiteralPath $probeLog)
    if ($leak.Count -gt 0) { Write-Output ("ON-SCREEN TEST WINDOWS: {0} (see {1})" -f $leak.Count, $probeLog); exit 5 }
}
$t = $all[0]; $p = $all[1]; $f = $all[2]; $s = $all[3]
Write-Output ("Test: {0} (exit {1})" -f ($(if ($code -eq 0) {'OK'} else {'FAILED'}), $code))
Write-Output ("Combined Total: {0}  Passed: {1}  Failed: {2}  Skipped: {3}" -f $t, $p, $f, $s)
Write-Output "Log: $log"
$bl = @(Get-Content (Join-Path $PSScriptRoot 'test-baseline.txt'))
$base = [int]$bl[0]
$baseSkip = [int](($bl | Where-Object { $_ -match '^skipped=' } | Select-Object -First 1) -replace 'skipped=', '')
if ($Filter) { Write-Output "CHUNK RUN (filter: $Filter): Total $t Passed $p Failed $f Skipped $s; baseline check skipped"; exit $(if ($code -eq 0) {0} else {$code}) }
$ok = ($code -eq 0 -and $t -ge $base -and $s -eq $baseSkip)
Write-Output ("Total {0} | Passed {1} | Failed {2} | Skipped {3} (baseline {4}) | {5}" -f $t, $p, $f, $s, $baseSkip, $(if ($ok) {'OK'} else {'FAIL'}))
if ($t -lt $base) { Write-Output ("TOTAL BELOW BASELINE ({0} < {1})" -f $t, $base); exit 3 }
if ($s -ne $baseSkip) { Write-Output ("SKIPPED {0} != BASELINE {1}" -f $s, $baseSkip); exit 4 }
exit $code
