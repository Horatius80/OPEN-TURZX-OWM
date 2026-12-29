// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.Editor;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T61a RED: DiskRebind pure planner tests (conflict detection + rebind plan)
// RED: DiskRebind class does not exist yet - compile error expected
public sealed class DiskRebindTests
{
    // DiskSnapshot record: Letters = drive letters, DiskCount = total physical disks
    private static IReadOnlyList<string> Letters(params string[] letters) => letters;
    private static DiskSnapshot Snapshot(params string[] letters) => new(Letters(letters), letters.Length);

    // OpenBarElement factory with disk binding
    private static OpenBarElement DiskVolume(string id, string sub, bool used = true)
    {
        var binding = used ? new OpenBinding { Key = "disk.volume.used", Sub = sub } : new OpenBinding();
        return new OpenBarElement
        {
            Id = id,
            Kind = "bar",
            Binding = binding
        };
    }

    private static OpenBarElement DiskTemp(string id, string sub, bool used = true)
    {
        var binding = used ? new OpenBinding { Key = "disk.temp", Sub = sub } : new OpenBinding();
        return new OpenBarElement
        {
            Id = id,
            Kind = "bar",
            Binding = binding
        };
    }

    private static OpenLabelElement NonDisk(string id)
    {
        return new OpenLabelElement
        {
            Id = id,
            Kind = "label",
            Binding = new OpenBinding { Key = "cpu.temp" }
        };
    }

    // KindOf tests
    [Fact]
    public void KindOf_DiskVolumeUsed_ReturnsVolumeLetter()
    {
        var el = DiskVolume("d1", "C");
        string kind = DiskRebind.KindOf(el);
        Assert.Equal("disk.volume.used", kind);
    }

    [Fact]
    public void KindOf_DiskTemp_ReturnsDiskTemp()
    {
        var el = DiskTemp("d1", "1");
        string kind = DiskRebind.KindOf(el);
        Assert.Equal("disk.temp", kind);
    }

    [Fact]
    public void KindOf_NonDiskBinding_ReturnsEmpty()
    {
        var el = NonDisk("n1");
        string kind = DiskRebind.KindOf(el);
        Assert.Equal("", kind);
    }

    [Fact]
    public void KindOf_NoBinding_ReturnsEmpty()
    {
        var el = new OpenLabelElement { Id = "n1", Kind = "label" };
        string kind = DiskRebind.KindOf(el);
        Assert.Equal("", kind);
    }

    // Conflicts tests
    [Fact]
    public void Conflicts_SameKeyAndSub_ExistingUsesIt_ReturnsConflict()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var copies = new[] { DiskVolume("c1", "C") };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Single(conflicts);
        Assert.Equal("c1", conflicts[0].Id);
    }

    [Fact]
    public void Conflicts_SameKeyAndSub_MultipleCopiesWithSameSub_ReturnsAllConflicts()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var copies = new[]
        {
            DiskVolume("c1", "C"),
            DiskVolume("c2", "C"),
            DiskVolume("c3", "C")
        };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Equal(3, conflicts.Count);
    }

    [Fact]
    public void Conflicts_EmptySub_NoConflict()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var copies = new[] { DiskVolume("c1", "") };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void Conflicts_DifferentSub_NoConflict()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var copies = new[] { DiskVolume("c1", "D") };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void Conflicts_NonDiskCopy_NoConflict()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var copies = new[] { NonDisk("n1") };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Empty(conflicts);
    }

    [Fact]
    public void Conflicts_MixedConflictsAndNonConflicts_ReturnsOnlyConflicts()
    {
        var existing = new[] { DiskVolume("e1", "C"), DiskVolume("e2", "D") };
        OpenElement[] copies =
        {
            DiskVolume("c1", "C"),  // conflict
            DiskVolume("c2", "E"),  // no conflict - free
            NonDisk("n1"),          // no conflict - non-disk
            DiskVolume("c3", "")    // no conflict - empty sub
        };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Single(conflicts);
        Assert.Equal("c1", conflicts[0].Id);
    }

    // Plan tests
    [Fact]
    public void Plan_NoConflicts_ReturnsNull()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var conflicts = Array.Empty<OpenBarElement>();
        var snap = Snapshot("C", "D", "E");
        var plan = DiskRebind.Plan(existing, conflicts, snap);
        Assert.Null(plan);
    }

    [Fact]
    public void Plan_OneConflict_OneFreeInstance_ReturnsPlan()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var conflicts = new[] { DiskVolume("c1", "C") };
        var snap = Snapshot("C", "D", "E");
        var plan = DiskRebind.Plan(existing, conflicts, snap);
        Assert.NotNull(plan);
        Assert.Single(plan);
        Assert.Equal("c1", plan[0].Element.Id);
        Assert.Equal("D", plan[0].NewSub);
    }

    [Fact]
    public void Plan_MultipleConflicts_MultipleFreeInstances_ReturnsPlans()
    {
        var existing = new[] { DiskVolume("e1", "C"), DiskVolume("e2", "D") };
        var conflicts = new[]
        {
            DiskVolume("c1", "C"),
            DiskVolume("c2", "D")
        };
        var snap = Snapshot("C", "D", "E", "F");
        var plan = DiskRebind.Plan(existing, conflicts, snap);
        Assert.Equal(2, plan!.Count);
        Assert.Equal("c1", plan[0].Element.Id);
        Assert.Equal("E", plan[0].NewSub);
        Assert.Equal("c2", plan[1].Element.Id);
        Assert.Equal("F", plan[1].NewSub);
    }

    [Fact]
    public void Plan_NoFreeInstance_ReturnsNull()
    {
        var existing = new[] { DiskVolume("e1", "C"), DiskVolume("e2", "D") };
        var conflicts = new[]
        {
            DiskVolume("c1", "C"),
            DiskVolume("c2", "D")
        };
        var snap = Snapshot("C", "D");  // no free instances
        var plan = DiskRebind.Plan(existing, conflicts, snap);
        Assert.Null(plan);
    }

    [Fact]
    public void Plan_EmptySub_NoRebindNeeded()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var conflicts = new[] { DiskVolume("c1", "") };  // empty sub never conflicts
        var snap = Snapshot("C", "D");
        var plan = DiskRebind.Plan(existing, conflicts, snap);
        Assert.Null(plan);
    }

    // Case-insensitive Sub comparison
    [Fact]
    public void Conflicts_SubCaseInsensitive_UpperLowerSame()
    {
        var existing = new[] { DiskVolume("e1", "C") };
        var copies = new[] { DiskVolume("c1", "c") };  // lowercase c = uppercase C
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Single(conflicts);
    }

    [Fact]
    public void Conflicts_SubWithColonCaseInsensitive()
    {
        var existing = new[] { DiskVolume("e1", "C:") };
        var copies = new[] { DiskVolume("c1", "c") };  // C: = C (case-insensitive)
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Single(conflicts);
    }

    // disk.temp tests
    [Fact]
    public void Conflicts_DiskTemp_SameIndex_Conflict()
    {
        var existing = new[] { DiskTemp("e1", "1") };
        var copies = new[] { DiskTemp("c1", "1") };
        var conflicts = DiskRebind.Conflicts(existing, copies);
        Assert.Single(conflicts);
    }

    [Fact]
    public void Plan_DiskTemp_OneConflict_OneFree_ReturnsPlan()
    {
        var existing = new[] { DiskTemp("e1", "1") };
        var conflicts = new[] { DiskTemp("c1", "1") };
        var snap = Snapshot("C", "D");  // DiskCount = 2, so index 2 is free (1-based)
        var plan = DiskRebind.Plan(existing, conflicts, snap);
        Assert.NotNull(plan);
        Assert.Equal("c1", plan[0].Element.Id);
        Assert.Equal("2", plan[0].NewSub);
    }

    // disk.activity is NOT rebound
    [Fact]
    public void KindOf_DiskActivity_ReturnsEmpty()
    {
        var binding = new OpenBinding { Key = "disk.activity", Sub = "1" };
        var el = new OpenBarElement { Id = "d1", Kind = "bar", Binding = binding };
        string kind = DiskRebind.KindOf(el);
        Assert.Equal("", kind);
    }
}
