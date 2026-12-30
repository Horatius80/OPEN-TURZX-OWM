// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.App.ViewModels;
using Lib = OpenTurzx.Core.Library;

namespace OpenTurzx.App.Shell;

// S09 6.1/6.2, S08 5.2-5.3: IThemeLibrary over the Core ThemeLibrary. Keys are Core theme ids.
internal sealed class LibraryThemeSource : IThemeLibrary
{
    private readonly Lib.ThemeLibrary _lib;
    private string _root => _lib.Root; // follows SwitchRoot (S19 1.8)

    private readonly Func<(int Width, int Height)?>? _resolution; // selected device size; null = flat layout

    public LibraryThemeSource(Lib.ThemeLibrary lib, string root, Func<(int Width, int Height)?>? resolution = null)
    {
        _lib = lib;
        _resolution = resolution;
    }

    // True when a stored theme carries this content hash (S08 5.2 dedupe key).
    public bool HasContentHash(string hash) =>
        _lib.ThemeIds().Any(id =>
        {
            var f = Path.Combine(Lib.ThemeLibrary.ResolveFolder(_root, id), "content.sha256");
            try { return File.Exists(f) && string.Equals(File.ReadAllText(f).Trim(), hash, StringComparison.Ordinal); }
            catch (IOException) { return false; }
        });

    public IReadOnlyList<string> Themes => _lib.ThemeIds().ToList();

    public string DisplayName(string key)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path.Combine(Lib.ThemeLibrary.ResolveFolder(_root, key), "theme.json")));
            var name = node?["name"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(name) ? key : name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return key;
        }
    }

    public bool Delete(string name)
    {
        if (!_lib.ThemeIds().Contains(name)) return false;
        _lib.Delete(name);
        return true;
    }

    public string Duplicate(string name) => _lib.Duplicate(name);

    public void ExportOpenFormat(string name, string destPath) => _lib.ExportOpenFormat(name, destPath, overwrite: true);

    public IReadOnlyList<string> ExportTurtheme(string name, string destPath, string version) =>
        _lib.ExportTurtheme(name, destPath, version, overwrite: true).Select(d => d.Message).ToList();

    public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy)
    {
        var p = policy == DuplicatePolicy.ImportAsCopy ? Lib.DuplicatePolicy.ImportAsCopy : Lib.DuplicatePolicy.Skip;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        Lib.ThemeImportResult r;
        var size = _resolution?.Invoke();
        if (Directory.Exists(path)) r = _lib.ImportManufacturerFolder(path, p);
        else if (ext == ".turtheme") r = _lib.ImportTurtheme(path, p, size?.Width, size?.Height);
        else if (ext is ".zip" or ".openturzx" or ".otheme") r = _lib.ImportArchive(path, p, size?.Width, size?.Height);
        else return new ThemeImportOutcome(ThemeImportStatus.Failed, "unsupported file type: " + ext);

        if (r.Errors.Count > 0 && r.Imported == 0) return new ThemeImportOutcome(ThemeImportStatus.Failed, r.Errors[0].Message);
        if (r.Imported == 0 && r.Skipped > 0) return new ThemeImportOutcome(ThemeImportStatus.Duplicate, null);
        return new ThemeImportOutcome(ThemeImportStatus.Imported, null);
    }
}

internal sealed class RecycleBinSink : Lib.IRecycleSink
{
    public void Recycle(string folderPath)
    {
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folderPath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Core falls back to a plain delete when the folder still exists.
        }
    }
}

// S09 6.1/6.2 WPF picker: multi-select files plus folder import; export via save dialog (.openturzx / .turtheme).
internal sealed class WpfThemeFilePicker : IThemeFilePicker
{
    private readonly Func<System.Windows.Window?> _owner;
    public WpfThemeFilePicker(Func<System.Windows.Window?> owner) => _owner = owner;

    public IReadOnlyList<string> PickImportFiles()
    {
        var result = new List<string>();
        UiThread.Run(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                CheckFileExists = true,
                Filter = "Themes (*.openturzx;*.otheme;*.turtheme;*.zip)|*.openturzx;*.otheme;*.turtheme;*.zip|All files (*.*)|*.*",
            };
            bool? ok = _owner() is { } w ? dlg.ShowDialog(w) : dlg.ShowDialog();
            if (ok == true) result.AddRange(dlg.FileNames);
        });
        return result;
    }

    // Manufacturer folder import (S08 5.2); not part of the VM seam yet.
    public string? PickImportFolder()
    {
        string? folder = null;
        UiThread.Run(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog();
            bool? ok = _owner() is { } w ? dlg.ShowDialog(w) : dlg.ShowDialog();
            if (ok == true) folder = dlg.FolderName;
        });
        return folder;
    }

    public ThemeExportTarget? PickExportTarget(string themeName)
    {
        ThemeExportTarget? target = null;
        UiThread.Run(() =>
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = themeName,
                OverwritePrompt = true,
                Filter = "OpenTURZX theme (*.openturzx)|*.openturzx|TURZX theme (*.turtheme)|*.turtheme",
            };
            bool? ok = _owner() is { } w ? dlg.ShowDialog(w) : dlg.ShowDialog();
            if (ok != true) return;
            target = dlg.FilterIndex == 2 || dlg.FileName.EndsWith(".turtheme", StringComparison.OrdinalIgnoreCase)
                ? new ThemeExportTarget(EnsureExt(dlg.FileName, ".turtheme"), ThemeExportFormat.Turtheme, "4.1.1.2")
                : new ThemeExportTarget(EnsureExt(dlg.FileName, ".openturzx"), ThemeExportFormat.OpenZip, null);
        });
        return target;
    }

    private static string EnsureExt(string path, string ext) =>
        path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? path : path + ext;
}
