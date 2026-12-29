// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OpenTurzx.App.ViewModels;

// S09 sec 7.1 (SImp), acceptance A21. RED stubs: behaviour not implemented yet.
// Adapter (App layer) wraps OpenTurzx.Core.Settings.LegacyImport.Preview/Apply; this project stays free of a Core reference.

public sealed record SettingsImportRow(string Field, string? Old, string? New);

public sealed record SettingsImportPreview(bool Readable, string Message, IReadOnlyList<SettingsImportRow> Rows);

public interface ISettingsImportSource
{
    SettingsImportPreview Preview(string path);

    // Receives only the rows the user kept ticked; called at most once per confirm.
    void Apply(IReadOnlyList<SettingsImportRow> rows);
}

public sealed class SettingsImportRowViewModel
{
    public SettingsImportRowViewModel(SettingsImportRow row)
    {
        Row = row;
    }

    public SettingsImportRow Row { get; }

    public string Field => Row.Field;

    public string? Old => Row.Old;

    public string? New => Row.New;

    public bool Include { get; set; } = true;
}

public sealed class SettingsImportViewModel
{
    private static readonly System.Text.RegularExpressions.Regex Forbidden = new(
        "shop|pwd|password|account|username|avatar",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private readonly ISettingsImportSource _source;
    private List<SettingsImportRowViewModel> _rows = new();
    private bool _readable;
    private string _errorText = string.Empty;
    private bool _done;

    public SettingsImportViewModel(ISettingsImportSource source)
    {
        _source = source;
    }

    public void Load(string path)
    {
        var preview = _source.Preview(path);
        _readable = preview.Readable;
        _errorText = preview.Readable ? string.Empty : preview.Message;
        _rows = new List<SettingsImportRowViewModel>();
        _done = false;
        if (!preview.Readable)
        {
            return;
        }

        foreach (var row in preview.Rows)
        {
            if (!Forbidden.IsMatch(row.Field))
            {
                _rows.Add(new SettingsImportRowViewModel(row));
            }
        }
    }

    public IReadOnlyList<SettingsImportRowViewModel> Rows => _rows;

    public bool Readable => _readable;

    public string ErrorText => _errorText;

    public bool CanConfirm => _readable && !_done;

    public Task ConfirmAsync()
    {
        if (!CanConfirm)
        {
            return Task.CompletedTask;
        }

        _done = true;
        var kept = new List<SettingsImportRow>();
        foreach (var r in _rows)
        {
            if (r.Include)
            {
                kept.Add(r.Row);
            }
        }

        _source.Apply(kept);
        return Task.CompletedTask;
    }

    public void Cancel()
    {
        _done = true;
    }
}
