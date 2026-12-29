// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T317 slice 1 (A-113): disk sub picker logic. Sub persists on same-key choose; SubChoices lists orig fixed entries
// (C..P letters, disks 1..10); ChooseSub sets only the binding Sub.
public sealed class DiskRebindSubPickerTests
{
    private static BindingPicker Picker() => new(id => "S:" + id, new HashSet<string>());

    private static (EditorDocument Doc, OpenElement El) RingDoc(OpenBinding? binding)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FakeClock());
        OpenElement ring = ElementFactory.Create(doc, "ring")!;
        ring.Binding = binding;
        doc.Model.Elements = new List<OpenElement> { ring };
        return (doc, ring);
    }

    private static OpenBinding Bound(string key, string sub) => new()
    {
        Key = key, Sub = sub, Min = 5, Max = 77, Invert = true, Decimals = 2, Unit = "u", ShowUnit = false, Fahrenheit = true, History = 33,
    };

    private static string SubAfterChoose(string oldKey, string oldSub, string newKey)
    {
        var (doc, ring) = RingDoc(Bound(oldKey, oldSub));
        IEditorCommand? cmd = Picker().Choose(doc, ring.Id, newKey);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        return doc.Find(ring.Id)!.Binding!.Sub;
    }

    [Fact]
    public void SameKeyChoose_KeepsSub_AndOtherFields_UndoRestores()
    {
        var (doc, ring) = RingDoc(Bound("disk.volume.used", "D"));
        doc.Execute(Picker().Choose(doc, ring.Id, "disk.volume.used")!);

        OpenBinding b = doc.Find(ring.Id)!.Binding!;
        Assert.Equal("D", b.Sub);
        Assert.Equal(5, b.Min);
        Assert.Equal(77, b.Max);
        Assert.Equal("u", b.Unit);

        doc.History.Undo();
        Assert.Equal("D", doc.Find(ring.Id)!.Binding!.Sub);
        Assert.Equal("disk.volume.used", doc.Find(ring.Id)!.Binding!.Key);
    }

    [Theory]
    [InlineData("DRVLOAD", "D", "disk.volume.used")]
    [InlineData("HDDTEMP", "2", "disk.temp")]
    [InlineData("disk.temp", "3", "HDDTEMP")]
    public void AliasKeyChoose_KeepsSub(string oldKey, string oldSub, string newKey)
        => Assert.Equal(oldSub, SubAfterChoose(oldKey, oldSub, newKey));

    [Theory]
    [InlineData("disk.volume.used", "D", "disk.temp")]
    [InlineData("disk.volume.used", "D", "cpu.load")]
    public void DifferentKeyChoose_ResetsSub(string oldKey, string oldSub, string newKey)
        => Assert.Equal("", SubAfterChoose(oldKey, oldSub, newKey));

    [Fact]
    public void NullOldBinding_SubEmpty()
    {
        var (doc, ring) = RingDoc(null);
        doc.Execute(Picker().Choose(doc, ring.Id, "disk.temp")!);
        Assert.Equal("", doc.Find(ring.Id)!.Binding!.Sub);
    }

    [Fact]
    public void UnresolvedKeys_DifferingByCase_CompareOrdinal_ResetSub()
        => Assert.Equal("", SubAfterChoose("zzz.custom", "X", "ZZZ.custom"));

    [Theory]
    [InlineData("cpu.load")]
    [InlineData("cpu.model")]
    [InlineData("none")]
    [InlineData("")]
    [InlineData(" ")]
    public void SubChoices_NonDisk_Empty(string key)
        => Assert.Empty(Picker().SubChoices(key, new[] { "A" }));

    [Fact]
    public void SubChoices_Volume_FixedLettersCtoP()
    {
        foreach (string key in new[] { "disk.volume.used", "DRVLOAD" })
        {
            IReadOnlyList<SubChoice> c = Picker().SubChoices(key, Array.Empty<string>());
            Assert.Equal(14, c.Count);
            Assert.Equal("CDEFGHIJKLMNOP", string.Concat(c.Select(x => x.Value)));
            Assert.All(c, x => Assert.Equal(x.Value, x.Display));
        }
    }

    [Fact]
    public void SubChoices_Volume_CurrentSubNormalized_NoDuplicate()
        => Assert.Equal(14, Picker().SubChoices("disk.volume.used", Array.Empty<string>(), "d:").Count);

    [Theory]
    [InlineData("disk.temp")]
    [InlineData("disk.activity")]
    [InlineData("HDDTEMP")]
    [InlineData("HDDUSED")]
    public void SubChoices_Disks_TenChoices_NamesApplied(string key)
    {
        IReadOnlyList<SubChoice> c = Picker().SubChoices(key, new[] { "Samsung", "", "WD" });
        Assert.Equal(10, c.Count);
        Assert.Equal(Enumerable.Range(1, 10).Select(i => i.ToString()), c.Select(x => x.Value));
        Assert.Equal("1 Samsung", c[0].Display);
        Assert.Equal("2", c[1].Display);
        Assert.Equal("3 WD", c[2].Display);
        Assert.Equal("4", c[3].Display);
        Assert.Equal("10", c[9].Display);
    }

    [Fact]
    public void SubChoices_Disks_EmptyNames_NumbersOnly_And_ExtraNamesIgnored()
    {
        IReadOnlyList<SubChoice> c = Picker().SubChoices("disk.temp", Array.Empty<string>());
        Assert.Equal(10, c.Count);
        Assert.All(c, x => Assert.Equal(x.Value, x.Display));

        string[] names = Enumerable.Range(1, 12).Select(i => "N" + i).ToArray();
        IReadOnlyList<SubChoice> d = Picker().SubChoices("disk.activity", names);
        Assert.Equal(10, d.Count);
        Assert.Equal("10", d[9].Value);
        Assert.Equal("10 N10", d[9].Display);
    }

    [Fact]
    public void SubChoices_CurrentSub_AppendedOnlyWhenMissing()
    {
        IReadOnlyList<SubChoice> a = Picker().SubChoices("disk.volume.used", Array.Empty<string>(), "z:");
        Assert.Equal(15, a.Count);
        Assert.Equal(new SubChoice("Z", "Z"), a[^1]);

        Assert.Equal(10, Picker().SubChoices("disk.temp", Array.Empty<string>(), "3").Count);
        Assert.Equal(11, Picker().SubChoices("disk.temp", Array.Empty<string>(), "11").Count);
        Assert.Equal(10, Picker().SubChoices("disk.temp", Array.Empty<string>(), "").Count);
        Assert.Equal(10, Picker().SubChoices("disk.temp", Array.Empty<string>(), null).Count);
        Assert.Empty(Picker().SubChoices("cpu.load", Array.Empty<string>(), "Z"));
    }

    [Fact]
    public void ChooseSub_SetsOnlySub_OneUndoStep()
    {
        var (doc, ring) = RingDoc(Bound("disk.volume.used", "C"));
        IEditorCommand? cmd = Picker().ChooseSub(doc, ring.Id, "E");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);

        OpenBinding b = doc.Find(ring.Id)!.Binding!;
        Assert.Equal("E", b.Sub);
        Assert.Equal("disk.volume.used", b.Key);
        Assert.Equal(5, b.Min);
        Assert.Equal(77, b.Max);
        Assert.True(b.Invert);
        Assert.Equal(2, b.Decimals);
        Assert.Equal("u", b.Unit);
        Assert.False(b.ShowUnit);
        Assert.True(b.Fahrenheit);
        Assert.Equal(33, b.History);

        doc.History.Undo();
        Assert.Equal("C", doc.Find(ring.Id)!.Binding!.Sub);
        Assert.False(doc.History.CanUndo);
    }

    [Fact]
    public void ChooseSub_Rejections()
    {
        var (doc, ring) = RingDoc(Bound("cpu.load", ""));
        Assert.Null(Picker().ChooseSub(doc, ring.Id, "1"));

        var (doc2, ring2) = RingDoc(null);
        Assert.Null(Picker().ChooseSub(doc2, ring2.Id, "1"));

        var (doc3, ring3) = RingDoc(Bound("disk.temp", "1"));
        Assert.Null(Picker().ChooseSub(doc3, "missing", "1"));
        Assert.Null(Picker().ChooseSub(doc3, ring3.Id, new string('x', 65)));
        Assert.Null(Picker().ChooseSub(doc3, ring3.Id, "a|b"));
        Assert.Null(Picker().ChooseSub(doc3, ring3.Id, null!));
        Assert.NotNull(Picker().ChooseSub(doc3, ring3.Id, new string('x', 64)));
    }

    [Fact]
    public void ChooseSub_EmptySub_Clears()
    {
        var (doc, ring) = RingDoc(Bound("disk.temp", "2"));
        IEditorCommand? cmd = Picker().ChooseSub(doc, ring.Id, "");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal("", doc.Find(ring.Id)!.Binding!.Sub);
    }
}
