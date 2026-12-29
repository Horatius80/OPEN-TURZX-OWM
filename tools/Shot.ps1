# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
# Renders one page off-screen (hidden desktop) to a sheet PNG and prints only its path.
# -Theme both: dark row above light row. -Ref <commit>: before|after columns; "before" comes from a temporary git worktree.
# Exit: 0 ok, 1 build/render/git failure, 2 unknown page.
param([Parameter(Mandatory)][string]$Page, [ValidateSet('dark','light','both')][string]$Theme = 'both', [string]$Ref = '', [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$pages = 'Info','Device','Settings','SysInfo','Editor','Weather'
$pageName = $pages | Where-Object { $_ -eq $Page }
if (-not $pageName) { Write-Output "Unknown page '$Page'. Supported: $($pages -join ', ')"; exit 2 }
$root = Split-Path $PSScriptRoot -Parent
$testRel = 'tests\OpenTurzx.App.Tests\Views\ShotRenderTests.cs'
$themes = if ($Theme -eq 'both') { 'dark','light' } else { @($Theme.ToLowerInvariant()) }
$outDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$tmp = Join-Path $env:TEMP ('owm-shot-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$worktree = Join-Path $tmp 'ref'
# no lingering build servers: they would keep files of the temporary worktree locked
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$env:UseSharedCompilation = 'false'

function Invoke-Render([string]$tree, [string]$state) {
    $build = & pwsh -NoProfile -File (Join-Path $tree 'tools\build.ps1')
    if ($LASTEXITCODE -ne 0) { throw "build failed ($state): $($build -join ' | ')" }
    foreach ($t in $themes) {
        $png = Join-Path $tmp "$state-$t.png"
        $log = Join-Path $root "work\shot-$state-$t.log"
        $cmdFile = Join-Path $tmp "$state-$t.cmd"
        $sln = Join-Path $tree 'OpenTurzx.sln'
        Set-Content -LiteralPath $cmdFile -Encoding ascii -Value @(
            '@echo off', "set `"SHOT_PAGE=$pageName`"", "set `"SHOT_THEME=$t`"", "set `"SHOT_OUT=$png`"",
            "dotnet test `"$sln`" --no-build -nologo --disable-build-servers --filter FullyQualifiedName~ShotRenderTests > `"$log`" 2>&1")
        $run = & pwsh -NoProfile -File 'X:\Claude\00-tools\Run-HiddenDesktop.ps1' -FilePath 'cmd.exe' -ArgumentList:"/d /c `"$cmdFile`"" -TimeoutSec 150
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $png)) { throw "render failed ($state, $t, exit $LASTEXITCODE), log: $log" }
    }
}

$code = 0
try {
    New-Item -ItemType Directory -Force $tmp, $outDir, (Join-Path $root 'work') | Out-Null
    $states = @('after')
    if ($Ref) {
        $sha = & git -C $root rev-parse --verify --quiet "$Ref^{commit}"
        if ($LASTEXITCODE -ne 0) { throw "commit not found: $Ref" }
        $added = & git -C $root worktree add --detach $worktree $sha 2>&1
        if ($LASTEXITCODE -ne 0) { throw "git worktree add failed: $($added -join ' | ')" }
        # the ref may predate the shot test (or hold an older one): render it with the current one
        Copy-Item -LiteralPath (Join-Path $root $testRel) -Destination (Join-Path $worktree $testRel) -Force
        Invoke-Render $worktree 'before'
        $states = 'before','after'
    }
    Invoke-Render $root 'after'

    Add-Type -AssemblyName System.Drawing
    $gap = 16
    $imgs = @{}
    foreach ($s in $states) { foreach ($t in $themes) { $imgs["$s-$t"] = [System.Drawing.Image]::FromFile((Join-Path $tmp "$s-$t.png")) } }
    try {
        $cellW = ($imgs.Values | Measure-Object Width -Maximum).Maximum
        $cellH = ($imgs.Values | Measure-Object Height -Maximum).Maximum
        $columns = @($states).Count
        $rows = @($themes).Count
        $sheet = [System.Drawing.Bitmap]::new([int]($columns * $cellW + ($columns - 1) * $gap), [int]($rows * $cellH + ($rows - 1) * $gap))
        $g = [System.Drawing.Graphics]::FromImage($sheet)
        try {
            $g.Clear([System.Drawing.Color]::Gray)
            for ($c = 0; $c -lt $columns; $c++) {
                for ($r = 0; $r -lt $rows; $r++) {
                    $img = $imgs["$(@($states)[$c])-$(@($themes)[$r])"]
                    $g.DrawImage($img, [int]($c * ($cellW + $gap)), [int]($r * ($cellH + $gap)), $img.Width, $img.Height)
                }
            }
            $sheetPath = Join-Path $outDir ("shot-{0}-{1}{2}.png" -f $pageName, $Theme.ToLowerInvariant(), $(if ($Ref) { '-ref' } else { '' }))
            $sheet.Save($sheetPath, [System.Drawing.Imaging.ImageFormat]::Png)
        } finally { $g.Dispose(); $sheet.Dispose() }
    } finally { $imgs.Values | ForEach-Object { $_.Dispose() } }
    Write-Output $sheetPath
} catch {
    Write-Output "Shot failed: $($_.Exception.Message)"
    $code = 1
} finally {
    if (Test-Path -LiteralPath $worktree) {
        $removed = & git -C $root worktree remove --force $worktree 2>&1
        if ($LASTEXITCODE -ne 0) { Write-Output "worktree not removed: $worktree ($($removed -join ' | '))"; $code = 1 }
    }
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction Continue }
}
exit $code
