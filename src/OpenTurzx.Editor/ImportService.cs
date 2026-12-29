// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public sealed record ImportResult(EditorDocument? Document, ConvertResult Report, bool IsUnsaved);

// File > Import: S05 tur -> ot in memory (sec 3.2). Source file never modified.
public sealed class ImportService(IEditorFileSystem fileSystem, IEditorClock clock)
{
    public IEditorFileSystem FileSystem { get; } = fileSystem;
    public IEditorClock Clock { get; } = clock;

    public ImportResult Import(string turthemePath)
    {
        ConvertResult report;
        try
        {
            byte[] input = FileSystem.ReadAllBytes(turthemePath);
            report = ThemeConverter.Convert(input, ConvertDirection.TurToOt,
                new ConvertOptions { InputDirectory = Path.GetDirectoryName(turthemePath) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyNotFoundException)
        {
            report = new ConvertResult
            {
                Status = ConvertStatus.Failed,
                Errors = new[] { new ConvertDiagnostic("E-INPUT", ex.Message) },
            };
            return new ImportResult(null, report, false);
        }
        if (report.OutputBytes is null)
        {
            return new ImportResult(null, report, false);
        }
        try
        {
            using var ms = new MemoryStream(report.OutputBytes);
            var doc = OpenThemeLoader.Load(ms);
            // S05 C01: the converter yields Background as 7-char #RRGGBB; the editor requires 9-char #AARRGGBB.
            if (doc.Background.Length == 7 && doc.Background[0] == '#')
                doc.Background = "#FF" + doc.Background[1..];
            return new ImportResult(new EditorDocument(doc, Clock), report, true);
        }
        catch (OpenThemeLoadException)
        {
            return new ImportResult(null, report, false);
        }
    }
}
