# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
# REL1 packaging: framework-dependent win-x64 publish, notices, source offer, zip, release checks.
param(
    [string]$Version,
    [switch]$WithSymbols,
    [string]$RepoUrl = 'https://github.com/Horatius80/Open-TURZX-OWM',
    [string]$FfmpegZip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $root 'work'
New-Item -ItemType Directory -Force $work | Out-Null
$log = Join-Path $work 'publish_last.log'
'' | Out-File $log -Encoding utf8

function Fail([string]$msg) {
    Write-Output "PUBLISH FAILED: $msg"
    Write-Output "Log: $log"
    exit 2
}

if (-not $Version) {
    $m = [regex]::Match((Get-Content (Join-Path $root 'Directory.Build.props') -Raw), '<Version>\s*([^<\s]+)\s*</Version>')
    $Version = if ($m.Success) { $m.Groups[1].Value } else { '0.1.0' }
}
$name = "OpenTURZX-$Version-win-x64"
$outRoot = Join-Path $root 'builds\release'
$out = Join-Path $outRoot $name
$zip = Join-Path $outRoot "$name.zip"
$sln = Join-Path $root 'OpenTurzx.sln'
$app = Join-Path $root 'src\OpenTurzx.App'
$changelog = Join-Path $root "docs\changelog\v$Version.md"
$changelogOut = Join-Path $outRoot 'CHANGELOG.md'
$sumsOut = Join-Path $outRoot 'SHA256SUMS.txt'

# A release without its changelog stops here, before anything is removed or built.
if (-not (Test-Path -LiteralPath $changelog -PathType Leaf)) { Fail "changelog missing: $changelog (write it before publishing version $Version)" }

if (Test-Path $out) { Get-ChildItem $out -Force | Remove-Item -Recurse -Force; Remove-Item $out -Force -ErrorAction SilentlyContinue }
if (Test-Path $zip) { Remove-Item $zip -Force }
# Files left by an earlier release must not survive a publish that fails half way.
foreach ($old in $changelogOut, $sumsOut) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force } }
New-Item -ItemType Directory -Force $out | Out-Null

# 1. Locked restore (A11), then publish
& dotnet restore $sln -nologo --disable-build-servers --locked-mode 2>&1 | Out-File $log -Append -Encoding utf8
if ($LASTEXITCODE -ne 0) { Fail 'locked restore failed (packages.lock.json out of date?)' }

function Invoke-Publish([string]$proj, [string]$dest = $out, [string[]]$extra = @(), [string]$sc = 'false') {
    $a = @('publish', $proj, '-c', 'Release', '-r', 'win-x64', '--self-contained', $sc, '-o', $dest,
           '-nologo', '--disable-build-servers', '-m:1', "-p:Version=$Version")
    $a += $extra
    if ($WithSymbols) { $a += '-p:DebugType=portable' } else { $a += @('-p:DebugType=none', '-p:DebugSymbols=false') }
    & dotnet @a 2>&1 | Out-File $log -Append -Encoding utf8
    return $LASTEXITCODE
}
$rc = Invoke-Publish $app
if ($rc -ne 0 -and (Select-String -Path $log -Pattern 'BG1002|RG1000|CS2001|MSB3061' -Quiet)) {
    Write-Output 'WPF obj flake: cleaning src\OpenTurzx.App\obj and retrying'
    & dotnet build-server shutdown 2>&1 | Out-Null
    Remove-Item (Join-Path $app 'obj') -Recurse -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    $rc = Invoke-Publish $app
}
if ($rc -ne 0) { Fail 'dotnet publish failed' }
$rcEd = Invoke-Publish (Join-Path $root 'src\OpenTurzx.EditorApp')
if ($rcEd -ne 0) { Fail 'dotnet publish of OpenTurzx.EditorApp failed' }
# HLP11 / S34: single-file adds ILLink.Tasks at restore -> keep it out of the locked csproj/lock files, restore against a scratch lock file here
# HLP11 / S34: FPS helper ships as ONE framework-dependent single-file exe next to OpenTURZX.exe
$helperStage = Join-Path $outRoot "$name-helper-stage"
if (Test-Path $helperStage) { Remove-Item $helperStage -Recurse -Force }
$helperLock = Join-Path $work 'helper-publish.lock.json'; Remove-Item $helperLock -Force -ErrorAction SilentlyContinue
$rc = Invoke-Publish (Join-Path $root 'src\OpenTurzx.Helper') $helperStage @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true', "-p:NuGetLockFilePath=$helperLock") 'true'
if ($rc -ne 0) { Fail 'dotnet publish of OpenTurzx.Helper failed' }
if ($rc -eq 0) { Copy-Item (Join-Path $helperStage 'OpenTURZX.Helper.exe') (Join-Path $out 'OpenTURZX.Helper.exe') -Force -ErrorAction SilentlyContinue }
if (Test-Path $helperStage) { Remove-Item $helperStage -Recurse -Force }
if (-not (Test-Path (Join-Path $out 'OpenTURZX.Helper.exe'))) { Fail 'OpenTURZX.Helper.exe missing from publish output (HLP11)' }

# 1a2. Boot Service (v0.1.2): single-file self-contained pre-logon / lock-screen standby service
$bootStage = Join-Path $work 'boot-stage'
if (Test-Path $bootStage) { Remove-Item $bootStage -Recurse -Force }
$bootLock = Join-Path $work 'boot-publish.lock.json'; Remove-Item $bootLock -Force -ErrorAction SilentlyContinue
$rc = Invoke-Publish (Join-Path $root 'src\OpenTurzx.BootService') $bootStage @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true', "-p:NuGetLockFilePath=$bootLock") 'true'
if ($rc -ne 0) { Fail 'dotnet publish of OpenTurzx.BootService failed' }
if ($rc -eq 0) { Copy-Item (Join-Path $bootStage 'OpenTURZX.BootService.exe') (Join-Path $out 'OpenTURZX.BootService.exe') -Force -ErrorAction SilentlyContinue }
if (Test-Path $bootStage) { Remove-Item $bootStage -Recurse -Force }
if (-not (Test-Path (Join-Path $out 'OpenTURZX.BootService.exe'))) { Fail 'OpenTURZX.BootService.exe missing from publish output' }
if (-not $WithSymbols) { Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item -Force }

# 1b. FFmpeg (T322): pinned GPL build from third-party\ffmpeg.json, sha256 verified, shipped next to OpenTURZX.exe
$ffJsonPath = Join-Path $root 'third-party\ffmpeg.json'
if (-not (Test-Path $ffJsonPath)) { Fail 'third-party\ffmpeg.json missing' }
try { $ff = Get-Content $ffJsonPath -Raw | ConvertFrom-Json } catch { Fail "third-party\ffmpeg.json unparsable: $($_.Exception.Message)" }
foreach ($k in 'name', 'version', 'spdx', 'copyright', 'url', 'sha256', 'sizeBytes', 'zipRoot', 'exeEntries', 'sourceUrl', 'buildRecipeUrl') { if (-not $ff.$k) { Fail "third-party\ffmpeg.json key missing: $k" } }
if ($ff.sha256 -cnotmatch '^[0-9a-f]{64}$') { Fail 'third-party\ffmpeg.json sha256 is not 64 lowercase hex' }
if ($ff.url -notmatch '^https://' -or $ff.url -match 'latest') { Fail 'third-party\ffmpeg.json url must be an https pinned asset (no latest)' }
$ffSha256 = $ff.sha256
if ($FfmpegZip) {
    $ffZip = $FfmpegZip
    if (-not (Test-Path $ffZip)) { Fail "FfmpegZip not found: $FfmpegZip" }
} else {
    $ffCache = Join-Path $work 'ffmpeg-cache'
    New-Item -ItemType Directory -Force $ffCache | Out-Null
    $ffZip = Join-Path $ffCache "$ffSha256.zip"
    if ((Test-Path $ffZip) -and ((Get-FileHash $ffZip -Algorithm SHA256).Hash -ine $ffSha256)) { Remove-Item $ffZip -Force }
    if (-not (Test-Path $ffZip)) {
        $ffPart = "$ffZip.part"
        Write-Output "Downloading FFmpeg $($ff.version) ($($ff.sizeBytes) bytes)"
        try { Invoke-WebRequest -Uri $ff.url -OutFile $ffPart -UseBasicParsing } catch { Remove-Item $ffPart -Force -ErrorAction SilentlyContinue; Fail "FFmpeg download failed: $($_.Exception.Message)" }
        Move-Item $ffPart $ffZip -Force
    }
}
$ffActual = (Get-FileHash $ffZip -Algorithm SHA256).Hash
if ($ffActual -ine $ffSha256) {
    if (-not $FfmpegZip) { Remove-Item $ffZip -Force }
    Fail "FFmpeg zip sha256 mismatch: expected $ffSha256, got $ffActual"
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$ffArchive = [IO.Compression.ZipFile]::OpenRead($ffZip)
try {
    foreach ($rel in $ff.exeEntries) {
        $ffEntry = $ffArchive.GetEntry("$($ff.zipRoot)/$rel")
        if (-not $ffEntry) { Fail "FFmpeg zip entry missing: $($ff.zipRoot)/$rel" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($ffEntry, (Join-Path $out (Split-Path $rel -Leaf)), $true)
    }
} finally { $ffArchive.Dispose() }
if (-not (Test-Path (Join-Path $out 'ffmpeg.exe')) -or (Get-Item (Join-Path $out 'ffmpeg.exe')).Length -eq 0) { Fail 'ffmpeg.exe missing from publish output (T322)' }
if (-not (Test-Path (Join-Path $out 'ffprobe.exe')) -or (Get-Item (Join-Path $out 'ffprobe.exe')).Length -eq 0) { Fail 'ffprobe.exe missing from publish output (T322)' }

# 2. Map shipped third-party DLLs to packages via project.assets.json
$helperProj = Join-Path $root 'src\OpenTurzx.Helper'
$assets = Get-Content (Join-Path $app 'obj\project.assets.json') -Raw | ConvertFrom-Json
$pkgRoot = @($assets.packageFolders.PSObject.Properties.Name)[0]
$allow = Get-Content (Join-Path $root 'third-party\allowlist.json') -Raw | ConvertFrom-Json
$dllToPkg = @{}
$helperAssets = Get-Content (Join-Path $helperProj 'obj\project.assets.json') -Raw | ConvertFrom-Json
$helperDlls = @{}   # S34: DLLs bundled inside OpenTURZX.Helper.exe (not on disk in $out)
$assetSets = @($assets, $helperAssets)
foreach ($tgt in ($assetSets | ForEach-Object { $s = $_; $_.targets.PSObject.Properties | ForEach-Object { [pscustomobject]@{ Name = $_.Name; Value = $_.Value; Helper = [bool]($s -eq $helperAssets) } } })) {
    if ($tgt.Name -notmatch 'win-x64') { continue }
    foreach ($lib in $tgt.Value.PSObject.Properties) {
        $id, $ver = $lib.Name -split '/', 2
        if ($lib.Value.type -ne 'package') { continue }
        foreach ($sec in 'runtime', 'runtimeTargets') {
            if (-not $lib.Value.$sec) { continue }
            foreach ($f in $lib.Value.$sec.PSObject.Properties.Name) {
                if ($f -like '*.dll') { $dn = [IO.Path]::GetFileName($f); $dllToPkg[$dn] = @{ Id = $id; Version = $ver }; if ($tgt.Helper) { $helperDlls[$dn] = $true } }
            }
        }
    }
}
# Extra DLLs inside the TraceEvent package (docs\THIRDPARTY.md D5 row), in case not listed as runtime assets
$te = $allow | Where-Object { $_.id -eq 'Microsoft.Diagnostics.Tracing.TraceEvent' }
foreach ($d in 'Dia2Lib.dll', 'TraceReloggerLib.dll', 'Microsoft.Diagnostics.FastSerialization.dll') {
    if (-not $dllToPkg.ContainsKey($d)) { $dllToPkg[$d] = @{ Id = $te.id; Version = $te.version } }
}

$rows = @()
$helperText = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes((Join-Path $out 'OpenTURZX.Helper.exe')))  # bundle manifest lists the embedded DLL names
$shipped = @(Get-ChildItem $out -Filter *.dll | Where-Object { $_.Name -notlike 'OpenTurzx.*' } | ForEach-Object { $_.Name }) + @($helperDlls.Keys | Where-Object { $_ -notlike 'OpenTurzx.*' -and $helperText.Contains($_) })
foreach ($dllName in ($shipped | Sort-Object -Unique)) {
    $f = [pscustomobject]@{ Name = $dllName }
    $p = $dllToPkg[$f.Name]
    if (-not $p) { Fail "shipped DLL $($f.Name) maps to no package" }
    $lic = "$($p.Id)-$($p.Version).txt"
    $src = Join-Path $root "third-party\licenses\$lic"
    if (-not (Test-Path $src) -or (Get-Item $src).Length -eq 0) { Fail "licence file missing: $lic" }
    $nuspec = Join-Path $pkgRoot ("{0}\{1}\{0}.nuspec" -f $p.Id.ToLowerInvariant(), $p.Version)
    $spdx = 'UNKNOWN'; $copy = ''
    if (Test-Path $nuspec) {
        $x = [xml](Get-Content $nuspec -Raw)
        $md = $x.package.metadata
        if ($md.license.'#text') { $spdx = $md.license.'#text' }
        if ($md.copyright) { $copy = ($md.copyright -replace '[^\x20-\x7E]', '(c)') }
    }
    $rows += "| $($f.Name) | $($p.Id) | $($p.Version) | $spdx | $copy | licenses/$lic | No |"
}
$fonts = @(
    @{ Family = 'Audiowide'; Spdx = 'OFL-1.1'; Copyright = '(c) 2012 Brian J. Bonislawsky DBA Astigmatic (AOETI)'; LicFile = 'Audiowide-OFL.txt' },
    @{ Family = 'Oxanium'; Spdx = 'OFL-1.1'; Copyright = '(c) 2019 The Oxanium Project Authors'; LicFile = 'Oxanium-OFL.txt' },
    @{ Family = 'Roboto Condensed'; Spdx = 'OFL-1.1'; Copyright = '(c) 2011 The Roboto Project Authors'; LicFile = 'RobotoCondensed-OFL.txt' },
    @{ Family = 'Selawik'; Spdx = 'OFL-1.1'; Copyright = '(c) 2015 Microsoft Corporation'; LicFile = 'OFL-Selawik-1.1.txt' },
    @{ Family = 'Noto Sans CJK'; Spdx = 'OFL-1.1'; Copyright = '(c) 2014-2021 Adobe (http://www.adobe.com/)'; LicFile = 'NotoSansCJK-OFL.txt' },
    @{ Family = 'Fluent System Icons'; Spdx = 'MIT'; Copyright = '(c) 2020 Microsoft Corporation'; LicFile = 'LICENSE-FluentSystemIcons-MIT.txt' }
)
$fontDir = Join-Path $root 'src\OpenTurzx.App\Assets\Fonts'
foreach ($ft in $fonts) {
    $fsrc = Join-Path $fontDir $ft.LicFile
    if (-not (Test-Path $fsrc) -or (Get-Item $fsrc).Length -eq 0) { Fail "font licence file missing: $($ft.LicFile)" }
    $rows += "| $($ft.Family) (embedded in OpenTURZX.exe) | $($ft.Family) | - | $($ft.Spdx) | $($ft.Copyright) | licenses/$($ft.LicFile) | No |"
}
$rows += "| ffmpeg.exe, ffprobe.exe | $($ff.name) | $($ff.version) | $($ff.spdx) | $($ff.copyright) | licenses/COPYING.GPLv3 | No |"
$notice = @(
    '# Third-party notices', '',
    'OpenTURZX is licensed under GPL-3.0-or-later (see LICENSE). It redistributes the following third-party components unmodified.', '',
    '| File | Package | Version | SPDX | Copyright | Licence text | Modified |',
    '|---|---|---|---|---|---|---|'
) + $rows + @('', "FFmpeg (ffmpeg.exe, ffprobe.exe) is the unmodified upstream GPL build; corresponding source: $($ff.sourceUrl). No other native binaries are shipped.", '', 'Restored by the helper but not redistributed (supplied by the .NET runtime): System.Reflection.TypeExtensions 4.7.0, System.IO.FileSystem.AccessControl 5.0.0.')
$notice -join "`n" | Set-Content (Join-Path $out 'THIRD-PARTY-NOTICES.md') -Encoding utf8

# 3. Source offer, LICENSE, licence texts
$tag = "v$Version"
$offer = @(
    '# Source offer', '',
    "OpenTURZX $Version is free software under the GNU General Public License version 3 or later.", '',
    "Corresponding source for this release (our code, build scripts, Directory.Packages.props and packages.lock.json) is available at git tag **$tag** of $RepoUrl.", '',
    "GPLv3 section 6: whenever you convey this object code you must convey the Corresponding Source, either with it or through a written offer, valid for at least three years, to give any third party a copy of the Corresponding Source, from a network server at no charge. This document is that written offer: obtain the source for tag $tag from the repository named above.",
    '',
    "FFmpeg (ffmpeg.exe, ffprobe.exe, GPL-3.0-or-later build $($ff.version)): corresponding source $($ff.sourceUrl); build recipe $($ff.buildRecipeUrl); binary distribution $($ff.url). Licence text: licenses/COPYING.GPLv3."
)
$offer -join "`n" | Set-Content (Join-Path $out 'SOURCE-OFFER.md') -Encoding utf8
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $out 'LICENSE')
$licDir = Join-Path $out 'licenses'
New-Item -ItemType Directory -Force $licDir | Out-Null
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $licDir 'COPYING.GPLv3')
Copy-Item (Join-Path $root 'third-party\licenses\*.txt') $licDir
foreach ($ft in $fonts) { Copy-Item (Join-Path $fontDir $ft.LicFile) $licDir }

$readme = @(
    "OpenTURZX $Version", '',
    'Install: unzip, run OpenTURZX.exe --install',
    'Installs per user (no admin) to %LOCALAPPDATA%\Programs\OpenTURZX, adds a Start-menu shortcut and an uninstall entry.',
    'Uninstall: Settings > Apps, or run OpenTURZX.exe --uninstall (add --quiet for no dialogs, --delete-settings to also remove your settings).',
    'Portable use: just run OpenTURZX.exe from the unzipped folder.',
    'FPS helper (optional, asks for administrator): OpenTURZX.Helper.exe is started on demand for the FPS overlay value and shows a Windows administrator prompt.'
)
$readme -join "`n" | Set-Content (Join-Path $out 'README.txt') -Encoding utf8

# 4. Zip
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal
# The changelog and the checksum list lie beside the zip, not inside it. The list names only the files of this release.
Copy-Item -LiteralPath $changelog -Destination $changelogOut -Force
$sums = foreach ($file in $zip, $changelogOut) { '{0}  {1}' -f (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path $file -Leaf) }
# Lower-case hex, two spaces, file name, LF line ends and no byte order mark, the form sha256sum -c reads.
[IO.File]::WriteAllText($sumsOut, ($sums -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
$zipMb = '{0:N2}' -f ((Get-Item $zip).Length / 1MB)
Write-Output "Release: $out"
Write-Output "Zip: $zip ($zipMb MB)"

# 5. Release checks
$trxDir = Join-Path $work 'trx-release'
if (Test-Path $trxDir) { Remove-Item $trxDir -Recurse -Force }
$env:OPENTURZX_RELEASE_DIR = $out
$env:OPENTURZX_WITH_SYMBOLS = $(if ($WithSymbols) { '1' } else { '0' })
$tlog = Join-Path $work 'release_tests_last.log'
& dotnet test (Join-Path $root 'tests\OpenTurzx.Release.Tests') -nologo --disable-build-servers --logger trx --results-directory $trxDir 2>&1 | Out-File $tlog -Encoding utf8
$code = $LASTEXITCODE
$t = 0; $p = 0; $f = 0
Get-ChildItem $trxDir -Filter *.trx -ErrorAction SilentlyContinue | ForEach-Object {
    $c = ([xml](Get-Content -LiteralPath $_.FullName -Raw)).TestRun.ResultSummary.Counters
    $t += [int]$c.total; $p += [int]$c.passed; $f += [int]$c.failed
}
Write-Output ("Release checks: Total {0}  Passed {1}  Failed {2}" -f $t, $p, $f)
Write-Output "Log: $tlog"
if ($code -ne 0 -or $t -eq 0 -or $f -ne 0) {
    Select-String -Path $tlog -Pattern '^\s+Failed ' | Select-Object -First 5 | ForEach-Object { Write-Output $_.Line.Trim() }
    Write-Output 'RELEASE CHECKS FAILED'
    exit 1
}
Write-Output 'RELEASE OK'
exit 0
