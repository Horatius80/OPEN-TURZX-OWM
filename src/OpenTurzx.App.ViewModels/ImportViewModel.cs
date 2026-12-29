// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.App.ViewModels;

// S09 sec 6.2 Imp. RED stub: members throw until the GREEN commit.
public interface IImportLibrary
{
    // Dry-run conflict check (no write).
    bool IsDuplicate(string path);
    ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy);
}

// S09 Imp.List row.
public sealed class ImportItem
{
    public ImportItem(string path, bool conflict) { Path = path; Conflict = conflict; }
    public string Path { get; }
    public bool Conflict { get; }
}

// S09 Imp window logic: sources -> pending list -> sequential import with progress, cancel and summary.
public sealed class ImportViewModel : INotifyPropertyChanged
{
    private static readonly HashSet<string> Rejected = new(StringComparer.OrdinalIgnoreCase)
    { ".exe", ".dll", ".bat", ".ps1", ".cmd", ".scr", ".msi", ".js", ".vbs" };

    private readonly IImportLibrary _library;
    private readonly List<ImportItem> _items = new();
    private readonly List<string> _errors = new();
    private readonly List<string> _summary = new();
    private int _progress;
    private bool _running;
    private volatile bool _cancel;

    public ImportViewModel(IImportLibrary library) { _library = library; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ImportItem> Items => _items;
    public IReadOnlyList<string> Errors => _errors;
    public IReadOnlyList<string> Summary => _summary;
    public int Progress => _progress;
    public bool IsRunning => _running;
    public bool CanStart => !_running && _items.Count > 0;

    public void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths) Add(path);
        Raise(nameof(Items)); Raise(nameof(Errors)); Raise(nameof(CanStart));
    }

    public void AddFolder(string folder)
    {
        Add(folder);
        Raise(nameof(Items)); Raise(nameof(Errors)); Raise(nameof(CanStart));
    }

    private void Add(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        if (Rejected.Contains(ext))
        {
            _errors.Add($"Rejected executable file type: {System.IO.Path.GetFileName(path)}");
            return;
        }
        _items.Add(new ImportItem(path, _library.IsDuplicate(path)));
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (!CanStart) return;
        _cancel = false;
        _running = true;
        _summary.Clear();
        SetProgress(0);
        Raise(nameof(IsRunning)); Raise(nameof(CanStart)); Raise(nameof(Summary));
        try
        {
            await Task.Yield();
            var total = _items.Count;
            for (var i = 0; i < total; i++)
            {
                if (_cancel || cancellationToken.IsCancellationRequested)
                {
                    _summary.Add("Cancelled: " + (total - i) + " item(s) not imported");
                    break;
                }
                var path = _items[i].Path;
                var o = _library.ImportFile(path, DuplicatePolicy.Skip);
                _summary.Add($"{path}: {o.Status}" + (string.IsNullOrEmpty(o.Error) ? "" : " - " + o.Error));
                if (o.Warnings != null)
                    foreach (var w in o.Warnings) _summary.Add($"{path}: warning: {w}");
                SetProgress((i + 1) * 100 / total);
            }
            foreach (var e in _errors) _summary.Add(e);
        }
        finally
        {
            _running = false;
            Raise(nameof(Summary)); Raise(nameof(IsRunning)); Raise(nameof(CanStart));
        }
    }

    public void Cancel() => _cancel = true;

    private void SetProgress(int v) { _progress = v; Raise(nameof(Progress)); }
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// S09 Thm.Import seam: App window factory implements this and shows the Imp window.
public interface IImportWindowOpener
{
    void ShowImport();
}
