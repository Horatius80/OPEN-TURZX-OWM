# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
import re, json, subprocess, pathlib, sys
root = pathlib.Path(r"X:/Claude/05-projects/open-turzx-owm")
src = (root/"src/OpenTurzx.Core/Settings/SettingsStore.cs").read_text(encoding="utf-8")
blk = src.split('"""')[1]
blk = re.sub(r'@[A-Z]+@', 'null', blk)
d = json.loads(blk)
keys = set()
def walk(o, p):
    if isinstance(o, dict) and o:
        for k, v in o.items(): walk(v, f"{p}.{k}" if p else k)
    else: keys.add(p)
walk(d, "")
vm = (root/"src/OpenTurzx.App.ViewModels/ViewModels.cs").read_text(encoding="utf-8")
for m in re.finditer(r'"((?:telemetry|shell|display|net|info|update|themes|language|ui|fps|sensors|weather|devices|window)(?:\.[A-Za-z0-9]+)+)"', vm):
    keys.add(m.group(1))
excl = re.compile(r'(Settings[\/]SettingsStore\.cs|LegacyImport\.cs|ViewModels\.cs|[\/]Views[\/]|ui-ids\.json|[\/]lang[\/]|SettingsModel\.cs)')
rows = []
for k in sorted(keys):
    leaf = k.split(".")[-1]
    out = subprocess.run(["rg", "-l", "--fixed-strings", k, str(root/"src")], capture_output=True, text=True).stdout.split()
    readers = [pathlib.Path(f).name for f in out if not excl.search(f)]
    rows.append((k, readers))
for k, r in rows:
    print(f"{k}\t{len(r)}\t{','.join(sorted(set(r)))[:120]}")
