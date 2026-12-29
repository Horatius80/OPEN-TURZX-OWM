// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// S15 P9: swaps canvas W<->H only; element geometry is untouched. Not executable on a square
// canvas or when the canvas already has the requested orientation.
public sealed class OrientationCommand(bool horizontal) : IEditorCommand
{
    public bool Horizontal { get; } = horizontal;

    public string? MergeKey => null;
    public long EstimatedBytes => 64;

    public bool CanExecute(EditorDocument document)
    {
        var c = document.Model.Canvas;
        return c.Width != c.Height && (c.Width > c.Height) != Horizontal;
    }

    public void Do(EditorDocument document) => Swap(document);
    public void Undo(EditorDocument document) => Swap(document);

    private static void Swap(EditorDocument document)
    {
        var c = document.Model.Canvas;
        (c.Width, c.Height) = (c.Height, c.Width);
    }
}
