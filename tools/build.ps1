# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
param([ValidateSet("Debug","Release")][string]$Configuration = "Debug")
$root = Split-Path $PSScriptRoot -Parent
$log = Join-Path $root 'work\build_last.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
& dotnet build (Join-Path $root 'OpenTurzx.sln') -nologo -c $Configuration 2>&1 | Out-File $log -Encoding utf8
$code = $LASTEXITCODE
$w = (Select-String -Path $log -Pattern ' warning ' -SimpleMatch).Count
$e = (Select-String -Path $log -Pattern ' error ' -SimpleMatch).Count
Write-Output ("Build: {0} (exit {1}) warnings={2} errors={3}" -f ($(if ($code -eq 0) {'OK'} else {'FAILED'}), $code, $w, $e))
Write-Output "Log: $log"
exit $code
