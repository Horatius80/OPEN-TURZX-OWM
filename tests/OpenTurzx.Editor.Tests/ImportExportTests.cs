// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Linq;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;
using ConvertStatus = OpenTurzx.Core.Conversion.ConvertStatus;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;

namespace OpenTurzx.Editor.Tests;

// A20 (E25), A21 (E26), R01, R02 (sec 7): import/export through S05.
public class ImportExportTests
{
    private const string TurPath = @"C:\in\ring.turtheme";
    private const string ExportPath = @"C:\out\ring.turtheme";

    private static FakeEditorFileSystem FsWithTur(byte[] tur)
    {
        var fs = new FakeEditorFileSystem();
        fs.Files[TurPath] = tur;
        return fs;
    }

    // S05 tur -> ot never sets Binding.Invert (RichMapper Invert = false), so the inverted ring binding is
    // injected on the imported model to exercise the ot -> tur W-LOSS-INVERT path.
    private static EditorDocument ImportedRingWithInvertedBinding(FakeEditorFileSystem fs, FakeClock clock)
    {
        ImportResult imported = new ImportService(fs, clock).Import(TurPath);
        Assert.NotNull(imported.Document);
        OpenRingElement ring = Assert.IsType<OpenRingElement>(imported.Document!.Elements[0]);
        Assert.NotNull(ring.Binding);
        ring.Binding!.Invert = true;
        return imported.Document;
    }

    private static ExportDryRun DryRunWithLoss(ExportService export, EditorDocument doc)
    {
        ExportDryRun dry = export.DryRun(doc, new ExportOptions());
        Assert.Contains(dry.Losses, d => d.Code == "W-LOSS-INVERT");
        Assert.NotNull(dry.Output);
        return dry;
    }

    [Fact]
    public void A20_ImportFixture_OpensNewUnsavedThemeWithS05Report()
    {
        byte[] tur = SyntheticTurFixture.RingTur();
        ConvertResult s05 = ThemeConverter.Convert(tur, ConvertDirection.TurToOt);
        Assert.NotEqual(ConvertStatus.Failed, s05.Status);
        var fs = FsWithTur(tur);

        ImportResult result = new ImportService(fs, new FakeClock()).Import(TurPath);

        Assert.NotNull(result.Document);
        Assert.True(result.IsUnsaved);
        Assert.Equal(s05.Warnings.Count, result.Report.Warnings.Count);
        Assert.Equal(s05.Losses.Count, result.Report.Losses.Count);
        Assert.Equal(s05.Errors.Count, result.Report.Errors.Count);
        Assert.Equal(s05.Infos.Count, result.Report.Infos.Count);
        Assert.Equal(s05.ElementsIn, result.Report.ElementsIn);
        Assert.Equal(s05.ElementsOut, result.Report.ElementsOut);
        Assert.Equal(tur, fs.Files[TurPath]);
    }

    [Fact]
    public void A21_DryRunListsEntriesBeforeWriteAndWritesNothing()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        var clock = new FakeClock();
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, clock);
        var export = new ExportService(fs);

        ExportDryRun dry = DryRunWithLoss(export, doc);

        Assert.Empty(fs.WrittenPaths);
        Assert.False(fs.Files.ContainsKey(ExportPath));
    }

    [Fact]
    public void A21_Confirm_WritesExportFile()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, new FakeClock());
        var export = new ExportService(fs);
        ExportDryRun dry = DryRunWithLoss(export, doc);

        ExportResult written = export.Export(dry, ExportPath, confirmed: true);

        Assert.True(written.Written);
        Assert.True(fs.Files.ContainsKey(ExportPath));
        Assert.Equal(dry.Output, fs.Files[ExportPath]);
    }

    [Fact]
    public void A21_Cancel_WritesNothing()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, new FakeClock());
        var export = new ExportService(fs);
        ExportDryRun dry = DryRunWithLoss(export, doc);

        ExportResult cancelled = export.Export(dry, ExportPath, confirmed: false);

        Assert.False(cancelled.Written);
        Assert.Empty(fs.WrittenPaths);
        Assert.False(fs.Files.ContainsKey(ExportPath));
    }

    [Fact]
    public void A21_StrictWithLoss_WritesNothing()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, new FakeClock());
        var export = new ExportService(fs);

        ExportDryRun strict = export.DryRun(doc, new ExportOptions(Strict: true));

        Assert.Equal(ConvertStatus.FailedStrict, strict.Status);
        Assert.Contains(strict.Losses, d => d.Code == "W-LOSS-INVERT");
        ExportResult result = export.Export(strict, ExportPath, confirmed: true);
        Assert.False(result.Written);
        Assert.Empty(fs.WrittenPaths);
        Assert.False(fs.Files.ContainsKey(ExportPath));
    }

    [Theory]
    [InlineData("io")]
    [InlineData("denied")]
    public void A21_FailedExport_LeavesNoTempFileAndKeepsOldTarget(string failure)
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, new FakeClock());
        var export = new ExportService(fs);
        ExportDryRun dry = DryRunWithLoss(export, doc);
        byte[] oldTarget = dry.Output!;
        fs.Files[ExportPath] = oldTarget;
        fs.ReplaceFailure = failure == "io"
            ? new IOException("injected replace failure")
            : new UnauthorizedAccessException("injected access denied");

        ExportResult result = export.Export(dry, ExportPath, confirmed: true);

        Assert.False(result.Written);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.False(fs.Files.ContainsKey(ExportPath + ".tmp"));
        Assert.Equal(oldTarget, fs.Files[ExportPath]);
    }

    [Fact]
    public void A21_SuccessAndRefusedDryRun_HaveNoError()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, new FakeClock());
        var export = new ExportService(fs);
        ExportDryRun dry = DryRunWithLoss(export, doc);

        ExportResult written = export.Export(dry, ExportPath, confirmed: true);
        Assert.Null(written.Error);
        Assert.True(written.Written);

        ExportResult refused = export.Export(dry, ExportPath, confirmed: false);
        Assert.False(refused.Written);
        Assert.Null(refused.Error);
    }

    [Fact]
    public void A21_ExportLeavesDirtyStateUnchanged()
    {
        var clock = new FakeClock();
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, clock);
        var tracker = new DirtyTracker(doc);
        tracker.MarkSaved();
        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("zz")));
        Assert.True(tracker.IsDirty);
        var export = new ExportService(fs);
        ExportDryRun dry = DryRunWithLoss(export, doc);

        export.Export(dry, ExportPath, confirmed: true);

        Assert.True(tracker.IsDirty);
    }

    [Fact]
    public void R01_InvertedRingImport_ReportMatchesS05AndExportDryRunListsLossInvert()
    {
        byte[] tur = SyntheticTurFixture.RingTur();
        ConvertResult s05 = ThemeConverter.Convert(tur, ConvertDirection.TurToOt);
        var fs = FsWithTur(tur);
        var clock = new FakeClock();

        ImportResult imported = new ImportService(fs, clock).Import(TurPath);

        Assert.NotNull(imported.Document);
        Assert.Equal(s05.Warnings.Select(w => w.Code), imported.Report.Warnings.Select(w => w.Code));
        Assert.Equal(s05.Losses.Select(l => l.Code), imported.Report.Losses.Select(l => l.Code));

        // Edit one label (E-series edit is an undoable command); the label is added, the ring is kept.
        EditorDocument doc = ImportedRingWithInvertedBinding(fs, clock);
        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("r01-label")));

        ExportDryRun dry = DryRunWithLoss(new ExportService(fs), doc);

        // Exported file re-imports through S05 (the full model-minus-losses comparison is covered by R02 and A21).
        ConvertResult reimport = ThemeConverter.Convert(dry.Output!, ConvertDirection.TurToOt);
        Assert.NotNull(reimport.OutputBytes);
    }

    [Fact]
    public void R02_UneditedImportThenExportToSource_ReconvertsToEqualModel()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        var clock = new FakeClock();
        ImportResult imported = new ImportService(fs, clock).Import(TurPath);
        Assert.NotNull(imported.Document);
        var export = new ExportService(fs);

        ExportDryRun dry = export.DryRun(imported.Document!, new ExportOptions(Target: "source"));
        Assert.NotNull(dry.Output);
        fs.Files[@"C:\in\back.turtheme"] = dry.Output!;
        ImportResult back = new ImportService(fs, clock).Import(@"C:\in\back.turtheme");
        Assert.NotNull(back.Document);
        Assert.Equal(EditorTestKit.SaveBytes(imported.Document!), EditorTestKit.SaveBytes(back.Document!));
    }

    [Fact]
    public void R02_ExportOfPaddedBackground_KeepsUnsetLegacyBackColor()
    {
        var fs = FsWithTur(SyntheticTurFixture.RingTur());
        var clock = new FakeClock();
        ImportResult imported = new ImportService(fs, clock).Import(TurPath);
        Assert.NotNull(imported.Document);

        ExportDryRun dry = new ExportService(fs).DryRun(imported.Document!, new ExportOptions(Target: "source"));
        Assert.NotNull(dry.Output);
        fs.Files[@"C:\in\back.turtheme"] = dry.Output!;
        ImportResult back = new ImportService(fs, clock).Import(@"C:\in\back.turtheme");
        Assert.NotNull(back.Document);

        var backColor = back.Document!.Model.Meta["legacy"].GetProperty("theme").GetProperty("backColor");
        Assert.Equal(0, backColor.GetProperty("state").GetInt32());
        Assert.Equal(0L, backColor.GetProperty("value").GetInt64());
        Assert.Equal("#FF000000", imported.Document!.Model.Background);
    }
}
