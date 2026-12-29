# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
# Detached helper started by test.ps1: every 5 s writes work\test_progress.json from the per-test lines of the growing logs;
# writes "finished":true once the parent test.ps1 process is gone (covers exit codes, timeouts, crashes).
# Line format (console logger verbosity=normal, en or cs): "  <Status> <FullTestName> [<time>]"; status Skipped/Přeskočeno -> done, Failed/Neúspěšné -> failed.
param([int]$ParentPid, [string]$Out, [string]$Log1, [string]$Log2, [string]$BlameDir, [string]$Current, [int]$Baseline, [switch]$Filtered)
function Get-LineCounts([string]$Path, [datetime]$Since) {
    $r = @(0, 0)  # done, failed
    if (-not (Test-Path -LiteralPath $Path) -or (Get-Item -LiteralPath $Path).LastWriteTime -lt $Since) { return $r }
    $fs = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    try { $text = (New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8)).ReadToEnd() } finally { $fs.Dispose() }
    foreach ($m in [regex]::Matches($text, '(?m)^  (\S+) \S.* \[<? ?[\d.,]+ ?\w+\]\s*$')) {
        $r[0]++
        if ($m.Groups[1].Value -match '^(Failed|Ne\S*)$') { $r[1]++ }
    }
    $r
}
function Get-PrevTotal {
    if ($Filtered) { return $null }
    $dirs = Get-ChildItem $BlameDir -Directory -Filter 'run-*' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -ne $Current } | Sort-Object Name -Descending
    foreach ($d in $dirs) {
        $sum = 0
        Get-ChildItem $d.FullName -Filter *.trx -ErrorAction SilentlyContinue | ForEach-Object { $sum += [int]([xml](Get-Content -LiteralPath $_.FullName -Raw)).TestRun.ResultSummary.Counters.total }
        if ($sum -ge $Baseline) { return $sum }
    }
    $Baseline
}
$start = Get-Date
$total = Get-PrevTotal
do {
    $alive = $null -ne (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)
    $c1 = Get-LineCounts $Log1 $start
    $c2 = Get-LineCounts $Log2 $start
    $done = $c1[0] + $c2[0]; $now = Get-Date
    $eta = if ($total -and $done -gt 0) { $start.AddSeconds(($now - $start).TotalSeconds / $done * $total).ToString('HH:mm') } else { $null }
    $o = [ordered]@{ started = $start.ToString('o'); done = $done; failed = $c1[1] + $c2[1]; total = $total; phase = $(if ($c2[0] -gt 0 -or (Test-Path $Log2) -and (Get-Item $Log2).LastWriteTime -ge $start) { 'pass2-activation' } else { 'pass1' }); updated = $now.ToString('o'); eta = $eta }
    if (-not $alive) { $o.finished = $true }
    ($o | ConvertTo-Json -Compress) | Set-Content -LiteralPath "$Out.tmp" -Encoding utf8
    Move-Item -LiteralPath "$Out.tmp" -Destination $Out -Force
    if ($alive) { Start-Sleep -Seconds 5 }
} while ($alive)
