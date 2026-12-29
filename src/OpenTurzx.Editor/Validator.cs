// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text.RegularExpressions;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public enum ValidationSeverity { Error, Warning }

public sealed record ValidationItem(string Code, ValidationSeverity Severity, string Message, string? ElementId);

// E39 validation panel model (S03 sec 6 codes). Runs the Core writer + loader over the current model (single validator).
public sealed partial class Validator
{
    // Live list of S03 sec 6 errors and warnings for the document.
    public IReadOnlyList<ValidationItem> Validate(EditorDocument document)
    {
        try
        {
            using var ms = new MemoryStream();
            OpenThemeWriter.Save(document.Model, ms);
            ms.Position = 0;
            OpenThemeDocument reloaded = OpenThemeLoader.Load(ms);
            return reloaded.Warnings
                .Select(w => new ValidationItem(w.Code, ValidationSeverity.Warning, w.Message, ElementAt(document, w.Path)))
                .ToList();
        }
        catch (OpenThemeLoadException ex)
        {
            return new[] { new ValidationItem(ex.Code, ValidationSeverity.Error, ex.Message, ElementAt(document, ex.Path)) };
        }
    }

    // Click-to-select: selects the item's element. Returns false when there is no element.
    public bool SelectFor(EditorDocument document, ValidationItem item)
    {
        if (item.ElementId is null || document.Find(item.ElementId) is null)
        {
            return false;
        }
        document.Selection.SelectOnly(item.ElementId);
        return true;
    }

    private static string? ElementAt(EditorDocument document, string? path)
    {
        if (path is null)
        {
            return null;
        }
        Match m = ElementPath().Match(path);
        return m.Success && int.Parse(m.Groups[1].Value) is int i && i < document.Elements.Count ? document.Elements[i].Id : null;
    }

    [GeneratedRegex(@"^\$\.elements\[(\d+)\]")]
    private static partial Regex ElementPath();
}
