# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
# Perf gate: Release-only, Category=Perf tests (excluded from tools/test.ps1). Prints PERF lines.
$root = Split-Path $PSScriptRoot -Parent
$sln = Join-Path $root 'OpenTurzx.sln'
& dotnet test $sln -c Release -nologo --disable-build-servers --filter "Category=Perf" --logger "console;verbosity=normal" 2>&1 | Select-String -Pattern 'PERF |Passed!|Failed!|error ' | ForEach-Object { $_.Line.Trim() }
exit $LASTEXITCODE
