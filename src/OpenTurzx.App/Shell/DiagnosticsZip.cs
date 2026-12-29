// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.IO.Compression;

namespace OpenTurzx.App.Shell;

// PM A-103 (UD:20), S08 sec 6.3: local diagnostics zip, the app's own logs only.
public static class DiagnosticsZip
{
    public static bool CreateZip(string logDir, string targetPath, Action<string> notify)
    {
        try
        {
            File.Delete(targetPath);
            using var zip = ZipFile.Open(targetPath, ZipArchiveMode.Create);
            if (Directory.Exists(logDir))
                foreach (var f in Directory.GetFiles(logDir, "app-*.log"))
                    zip.CreateEntryFromFile(f, Path.GetFileName(f));
            return true;
        }
        catch (Exception)
        {
            try { File.Delete(targetPath); }
            catch (Exception) { /* best-effort cleanup; the failure is reported below */ }
            notify("set.log.error");
            return false;
        }
    }
}
