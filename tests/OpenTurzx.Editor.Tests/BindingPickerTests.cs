// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A16 (E19, E20) binding picker: every S06 key listed; sample values from the fake generator; unavailable key shows
// "--" plus reason, binding allowed, badge set; ring offers numeric keys only. RED in E2.
public sealed class BindingPickerTests
{
    private static BindingPicker Picker() => new(id => "S:" + id, new HashSet<string> { "cpu.temp" });

    [Fact]
    public void A16_PickerListsEveryS06Key()
    {
        IReadOnlyList<BindingRow> rows = Picker().Rows("label");

        string[] expected = TelemetryCatalogue.Rows.Select(r => r.NeutralId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        string[] actual = rows.Select(r => r.NeutralId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(actual);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void A16_SampleValues_FollowFakeGenerator()
    {
        List<BindingRow> fake = Picker().Rows("label").Where(r => r.Availability == BindingAvailability.Fake).ToList();

        Assert.NotEmpty(fake);
        foreach (BindingRow row in fake)
        {
            Assert.Equal("S:" + row.NeutralId, row.SampleText);
        }
    }

    [Fact]
    public void A16_UnavailableKey_ShowsDashesReasonAllowsBindingAndBadge()
    {
        IReadOnlyList<BindingRow> rows = Picker().Rows("label");
        BindingRow temp = rows.Single(r => r.NeutralId == "cpu.temp");
        Assert.Equal(BindingAvailability.Unavailable, temp.Availability);
        Assert.Equal("--", temp.SampleText);
        Assert.False(string.IsNullOrWhiteSpace(temp.Reason));

        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(EditorTestKit.Label("l1")));
        var picker = Picker();
        IEditorCommand? command = picker.Choose(doc, "l1", "CPUTEMP");
        Assert.NotNull(command);
        doc.Execute(command!);

        OpenElement? bound = doc.Find("l1");
        Assert.NotNull(bound);
        Assert.NotNull(bound!.Binding);
        Assert.Equal("CPUTEMP", bound.Binding!.Key);
        Assert.Equal("unavailable", picker.BadgeFor(bound));
    }

    [Fact]
    public void A16_RingOffersNumericKeysOnly()
    {
        IReadOnlyList<BindingRow> rows = Picker().Rows("ring");

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.True(r.Numeric));
        Assert.Contains(rows, r => r.NeutralId == "cpu.load");
        Assert.DoesNotContain(rows, r => r.NeutralId == "cpu.model");
    }

    // T946 (A-171 slice 2): extra sensors from the optional provider are appended after the catalogue,
    // marked extra, numeric, keyed by ExtraSensor.Key.
    private static ExtraSensor T1 => new("t1", "Temp 1", "extra.t1", "°C", true);

    [Fact]
    public void T946_ExtraSensors_AppendedAfterCatalogue_MarkedExtraNumeric()
    {
        var picker = new BindingPicker(id => "S:" + id, new HashSet<string> { "cpu.temp" }, () => [T1]);
        IReadOnlyList<BindingRow> rows = picker.Rows("label");

        string[] catalogueIds = TelemetryCatalogue.Rows.Select(r => r.NeutralId).ToArray();
        BindingRow extra = rows.Last();
        Assert.Equal("extra.t1", extra.NeutralId);
        Assert.StartsWith("extra.", extra.Group);
        Assert.True(extra.Numeric);
        Assert.Equal(T1.Unit, extra.Unit);
        Assert.Null(extra.LegacyKey);
        // Appended after ALL catalogue rows.
        Assert.True(rows.Count > catalogueIds.Length);
        Assert.Equal(catalogueIds.Length, rows.Count - 1);
    }

    [Fact]
    public void T946_NoExtraSensors_ListUnchanged()
    {
        IReadOnlyList<BindingRow> withProvider = Picker().Rows("label");
        IReadOnlyList<BindingRow> withoutProvider = Picker().Rows("label");

        Assert.Equal(
            withoutProvider.Select(r => r.NeutralId).ToArray(),
            withProvider.Select(r => r.NeutralId).ToArray());
        Assert.DoesNotContain(withProvider, r => r.Group == "extra");
    }

    [Fact]
    public void T946_ExtraUnavailable_ShowsDashesAndReason()
    {
        var picker = new BindingPicker(id => "S:" + id, new HashSet<string> { "extra.t1" }, () => [T1]);
        IReadOnlyList<BindingRow> rows = picker.Rows("label");
        BindingRow extra = rows.Single(r => r.NeutralId == "extra.t1");

        Assert.Equal("--", extra.SampleText);
        Assert.Equal(BindingAvailability.Unavailable, extra.Availability);
        Assert.False(string.IsNullOrWhiteSpace(extra.Reason));
    }

    [Fact]
    public void T946_NumericKind_KeepsExtras()
    {
        var picker = new BindingPicker(id => "S:" + id, new HashSet<string>(), () => [T1]);
        IReadOnlyList<BindingRow> rows = picker.Rows("ring");

        Assert.Contains(rows, r => r.NeutralId == "extra.t1");
        Assert.All(rows, r => Assert.True(r.Numeric));
    }

    // S11 2.8 / ED7 (RED): picking "none" in the binding picker unbinds the element.
    private static (EditorDocument Doc, OpenElement El) BoundRingDoc()
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FakeClock());
        OpenElement ring = ElementFactory.Create(doc, "ring")!;
        ring.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
        doc.Model.Elements = new List<OpenElement> { ring };
        return (doc, ring);
    }

    private static IEditorCommand NoneCommand(EditorDocument doc, string elementId)
    {
        IEditorCommand? command = Picker().Choose(doc, elementId, "none");
        Assert.NotNull(command);
        return command!;
    }

    [Fact]
    public void S11_NoneChoice_RemovesBindingFromDocument()
    {
        var (doc, ring) = BoundRingDoc();
        Assert.Equal("CPULOAD", doc.Find(ring.Id)!.Binding!.Key);

        doc.Execute(NoneCommand(doc, ring.Id));

        Assert.Null(doc.Find(ring.Id)!.Binding);
    }

    [Fact]
    public void S11_NoneChoice_IsOneUndoStep_UndoRestoresOldBinding()
    {
        var (doc, ring) = BoundRingDoc();
        doc.Execute(NoneCommand(doc, ring.Id));
        Assert.Null(doc.Find(ring.Id)!.Binding);
        Assert.True(doc.History.CanUndo);

        doc.History.Undo();

        Assert.Equal("CPULOAD", doc.Find(ring.Id)!.Binding!.Key);
        Assert.False(doc.History.CanUndo);
    }

    [Fact]
    public void S11_NoneChoice_MarksDocumentDirty()
    {
        var (doc, ring) = BoundRingDoc();
        var tracker = new DirtyTracker(doc);
        tracker.MarkSaved();
        Assert.False(tracker.IsDirty);

        doc.Execute(NoneCommand(doc, ring.Id));

        Assert.Null(doc.Find(ring.Id)!.Binding);
        Assert.True(tracker.IsDirty);
    }

    [Fact]
    public void ED7_NoneChoice_LeavesElementUnboundAndRendersPlaceholder()
    {
        var (doc, ring) = BoundRingDoc();
        doc.Execute(NoneCommand(doc, ring.Id));

        Assert.Equal(ring.Id, Assert.Single(PlaceholderDetector.Detect(doc.Model)).ElementId);
    }
}
