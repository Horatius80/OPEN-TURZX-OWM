// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Export options (sec 3.3): target version (S05 --target), strict (S05 --strict), optional video folder.
public sealed record ExportOptions(string Target = "4.1.1.2", bool Strict = false, string? VideoDirectory = null);

// Dry-run result shown before any write (sec 3.3). Output is held in memory only.
public sealed record ExportDryRun(
    ConvertStatus Status,
    byte[]? Output,
    IReadOnlyList<ConvertDiagnostic> Warnings,
    IReadOnlyList<ConvertDiagnostic> Losses);

public sealed record ExportResult(bool Written, string? Path, string? Error = null);

// Export: S05 ot -> tur dry run first, write only on confirm (sec 3.3).
public sealed class ExportService(IEditorFileSystem fileSystem)
{
    public IEditorFileSystem FileSystem { get; } = fileSystem;

    // Runs the converter in memory; writes nothing.
    public ExportDryRun DryRun(EditorDocument document, ExportOptions options)
    {
        using var ms = new MemoryStream();
        var model = document.Model;
        string bg = model.Background;
        // Undo the opaque-alpha pad added on import: the converter compares colour strings.
        if (bg.Length == 9 && bg.StartsWith("#FF", StringComparison.OrdinalIgnoreCase))
        {
            model.Background = "#" + bg[3..];
        }
        try
        {
            OpenThemeWriter.Save(model, ms);
        }
        finally
        {
            model.Background = bg;
        }
        ConvertResult r = ThemeConverter.Convert(ms.ToArray(), ConvertDirection.OtToTur, new ConvertOptions
        {
            Target = options.Target,
            Strict = options.Strict,
            VideoDirectory = options.VideoDirectory,
        });
        return new ExportDryRun(r.Status, r.OutputBytes, r.Warnings, r.Losses);
    }

    // Writes only when confirmed and the dry run produced output (strict + loss = FailedStrict = no output).
    public ExportResult Export(ExportDryRun dryRun, string path, bool confirmed)
    {
        if (!confirmed || dryRun.Output is null)
        {
            return new ExportResult(false, null);
        }
        string temp = path + ".tmp";
        try
        {
            FileSystem.WriteAllBytes(temp, dryRun.Output);
            FileSystem.Replace(temp, path);
        }
        catch (IOException ex)
        {
            DeleteTempBestEffort(temp);
            return new ExportResult(false, null, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            DeleteTempBestEffort(temp);
            return new ExportResult(false, null, ex.Message);
        }
        return new ExportResult(true, path);
    }

    // Best effort: a failed export must not leave the temp file behind and the cleanup must never throw.
    private void DeleteTempBestEffort(string temp)
    {
        try
        {
            FileSystem.Delete(temp);
        }
        catch (Exception)
        {
        }
    }
}
