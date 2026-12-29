// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Editor.Infrastructure;

/// <summary>Adapts the editor UndoStack to LiveEditBehavior's IEditUndo seam (one commit = one SetPropertyCommand step).</summary>
public sealed class UndoStackEditUndo(UndoStack stack) : IEditUndo
{
    public int Position => stack.UndoDepth;

    // UndoStack merges by key + time window only; no explicit break API (Editor project untouched).
    public void BreakMerge() { }

    public void Discard() => stack.Discard();
}

/// <summary>IFontEdit over the font.family / font.size properties of the current selection; each set is one PropertyPanelModel command.</summary>
public sealed class PropertyFontEdit(PropertyPanelModel panel, Action afterCommit) : IFontEdit, INotifyPropertyChanged
{
    private string _family = Read(panel, "font.family");
    private string _size = Read(panel, "font.size");

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FontName => _family;

    public string FontFamilyName
    {
        get => _family;
        set
        {
            if (value == _family || !panel.SetValue("font.family", value)) return;
            _family = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FontName)));
            afterCommit();
        }
    }

    public string FontSize
    {
        get => _size;
        set
        {
            if (value == _size || !panel.SetValue("font.size", value)) return;
            _size = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FontSize)));
            afterCommit();
        }
    }

    private static string Read(PropertyPanelModel p, string name) =>
        p.Fields.FirstOrDefault(f => f.Name == name) is { Mixed: false } f ? f.Value : string.Empty;
}

/// <summary>T50b2: IFontEdit over the multi-selection font API of EditorViewModel (empty text = mixed; one ApplyFont per set).</summary>
public sealed class MultiFontEdit(EditorViewModel vm) : IFontEdit, FontPickerControl.IFontSession, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string FontName => vm.MultiFontFamily;

    public string FontFamilyName
    {
        get => vm.MultiFontFamily;
        set => vm.ApplyFont("font.family", value, "multi.font");
    }

    public string FontSize
    {
        get => vm.MultiFontSize;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            vm.ApplyFont("font.size", value, "multi.font");
        }
    }

    public bool? Bold
    {
        get => vm.MultiFontBold;
        set { if (value is bool b) vm.ApplyFont("font.bold", b, "multi.font"); }
    }

    public void NewSession() => vm.NewFontSession();

    /// <summary>Re-reads every value from the selection (selection change, undo, apply).</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
