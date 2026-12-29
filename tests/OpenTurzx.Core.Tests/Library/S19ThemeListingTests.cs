// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Library;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S19 sec 4 (GAP G7-G8, CORE part only): per-device gentle filter, natural sort + "<n>.<name>" numbering,
// prune of missing files, per-device remembered selection with fallback, empty list, shared lists per screen type.
// Headless: temp dirs only, no UI, no real %APPDATA%. RED until the API below exists:
//   ThemeListEntry(string ThemeId, string Name, string FilePath, int Width, int Height)   (library entry input)
//   DevicePanel(int Width, int Height, int RotationDegrees)                                (real panel size + rotation 0/90/180/270)
//   ThemeListItem(string ThemeId, string Name, int Number, string Label)                  (Label = "<n>.<name>")
//   ThemeListing.Build(IEnumerable<ThemeListEntry> entries, DevicePanel panel) -> IReadOnlyList<ThemeListItem>
//   RememberedTheme(int? Index, string? Name)                                              (devices.json: index + name without number)
//   ThemeSelectionResult(ThemeListItem? Selected, bool IsEmpty, bool WriteBack)
//   ThemeSelection.Resolve(IReadOnlyList<ThemeListItem> list, RememberedTheme? remembered) -> ThemeSelectionResult
public sealed class S19ThemeListingTests : IDisposable
{
    private readonly string _dir;

    public S19ThemeListingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "s19-listing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // Creates the theme file on disk (unless present=false) so Build's prune keeps it.
    private ThemeListEntry Entry(string id, string name, int w, int h, bool present = true)
    {
        string path = Path.Combine(_dir, id + ".turtheme");
        if (present) File.WriteAllBytes(path, new byte[] { 0x50, 0x4B });
        return new ThemeListEntry(id, name, path, w, h);
    }

    private static string[] Names(IReadOnlyList<ThemeListItem> items) => items.Select(i => i.Name).ToArray();
    private static string[] Labels(IReadOnlyList<ThemeListItem> items) => items.Select(i => i.Label).ToArray();

    private static readonly DevicePanel Landscape1920x480 = new(1920, 480, 0);
    private static readonly DevicePanel Nine2Inch1920x462 = new(1920, 462, 0);

    // ---- 4.1 gentle filter: only themes that fit the device panel size and orientation ----

    [Fact]
    public void Gentle_Landscape_1920x480_ShowsOnlyMatchingSize()
    {
        var entries = new[]
        {
            Entry("a", "wide480", 1920, 480),
            Entry("b", "wide462", 1920, 462),
            Entry("c", "tall", 480, 1920),
        };

        var items = ThemeListing.Build(entries, Landscape1920x480);

        Assert.Equal(new[] { "tall", "wide480" }, Names(items));
    }

    [Fact]
    public void Gentle_Rotation90_ShowsPortraitThemesOnly()
    {
        var entries = new[]
        {
            Entry("a", "wide480", 1920, 480),
            Entry("c", "tall", 480, 1920),
        };

        var items = ThemeListing.Build(entries, new DevicePanel(1920, 480, 90));

        Assert.Equal(new[] { "tall", "wide480" }, Names(items));
    }

    [Fact]
    public void Gentle_Rotation270_ShowsPortraitThemesOnly()
    {
        var entries = new[]
        {
            Entry("a", "wide480", 1920, 480),
            Entry("c", "tall", 480, 1920),
        };

        var items = ThemeListing.Build(entries, new DevicePanel(1920, 480, 270));

        Assert.Equal(new[] { "tall", "wide480" }, Names(items));
    }

    [Fact]
    public void Gentle_Nine2Inch_1920x462_ShowsOnlyHeight462()
    {
        var entries = new[]
        {
            Entry("a", "wide480", 1920, 480),
            Entry("b", "wide462", 1920, 462),
        };

        var items = ThemeListing.Build(entries, Nine2Inch1920x462);

        Assert.Equal(new[] { "wide462" }, Names(items));
    }

    // S01 A8: these buffers are portrait-shaped but the panel is landscape as mounted.
    [Theory]
    [InlineData(480, 1920, 0, "wide480")]
    [InlineData(480, 1920, 90, "wide480")]
    [InlineData(480, 1920, 180, "wide480")]
    [InlineData(480, 1920, 270, "wide480")]
    [InlineData(462, 1920, 0, "wide462")]
    [InlineData(462, 1920, 180, "wide462")]
    [InlineData(320, 960, 0, "wide320")]
    [InlineData(320, 960, 180, "wide320")]
    public void Gentle_LandscapeMountedPortraitBuffer_ShowsLandscapeThemesOnly(int w, int h, int rotation, string expected)
    {
        var entries = new[]
        {
            Entry("a", "wide480", 1920, 480),
            Entry("b", "wide462", 1920, 462),
            Entry("c", "wide320", 960, 320),
            Entry("d", "tall480", 480, 1920),
            Entry("e", "tall462", 462, 1920),
            Entry("f", "tall320", 320, 960),
        };

        var items = ThemeListing.Build(entries, new DevicePanel(w, h, rotation));

        Assert.Equal(new[] { expected.Replace("wide", "tall"), expected }, Names(items));
    }

    [Fact]
    public void Gentle_PhysicallyPortraitPanel_Rotation0_ShowsPortraitThemesOnly()
    {
        var entries = new[]
        {
            Entry("a", "wide", 1280, 800),
            Entry("b", "tall", 800, 1280),
        };

        var items = ThemeListing.Build(entries, new DevicePanel(800, 1280, 0));

        Assert.Equal(new[] { "tall", "wide" }, Names(items));
    }

    [Fact]
    public void Gentle_PortraitPanel_Rotation90_ShowsLandscapeThemes()
    {
        // Panel stored as 480x1920; rotated 90 it is a 1920x480 canvas, so landscape themes fit.
        var entries = new[]
        {
            Entry("a", "wide480", 1920, 480),
            Entry("c", "tall", 480, 1920),
        };

        var items = ThemeListing.Build(entries, new DevicePanel(480, 1920, 90));

        Assert.Equal(new[] { "tall", "wide480" }, Names(items));
    }

    // ---- 4.3 order and numbering ----

    [Fact]
    public void NaturalSort_TwoBeforeTen()
    {
        var entries = new[]
        {
            Entry("x10", "10.x", 1920, 480),
            Entry("x2", "2.x", 1920, 480),
        };

        var items = ThemeListing.Build(entries, Landscape1920x480);

        Assert.Equal(new[] { "2.x", "10.x" }, Names(items));
        Assert.Equal(new[] { "1.2.x", "2.10.x" }, Labels(items));
    }

    [Fact]
    public void NaturalSort_DigitRunsByValue_NumberedFromOne()
    {
        var entries = new[]
        {
            Entry("b10", "b10", 1920, 480),
            Entry("b2", "b2", 1920, 480),
            Entry("b1", "b1", 1920, 480),
        };

        var items = ThemeListing.Build(entries, Landscape1920x480);

        Assert.Equal(new[] { "1.b1", "2.b2", "3.b10" }, Labels(items));
        Assert.Equal(new[] { 1, 2, 3 }, items.Select(i => i.Number).ToArray());
    }

    [Fact]
    public void NaturalSort_IsCaseInsensitive()
    {
        var entries = new[]
        {
            Entry("t", "beta", 1920, 480),
            Entry("a2", "alpha2", 1920, 480),
            Entry("a", "Alpha", 1920, 480),
        };

        var items = ThemeListing.Build(entries, Landscape1920x480);

        Assert.Equal(new[] { "1.Alpha", "2.alpha2", "3.beta" }, Labels(items));
    }

    [Fact]
    public void NaturalSort_TiesBrokenByThemeId()
    {
        var entries = new[]
        {
            Entry("z1", "Same", 1920, 480),
            Entry("a1", "Same", 1920, 480),
        };

        var items = ThemeListing.Build(entries, Landscape1920x480);

        Assert.Equal(new[] { "a1", "z1" }, items.Select(i => i.ThemeId).ToArray());
    }

    // ---- 4.5 prune ----

    [Fact]
    public void Prune_MissingFile_IsDropped_AndNumberingRestartsAtOne()
    {
        var entries = new[]
        {
            Entry("a", "a", 1920, 480),
            Entry("b", "b", 1920, 480, present: false),
            Entry("c", "c", 1920, 480),
        };

        var items = ThemeListing.Build(entries, Landscape1920x480);

        Assert.Equal(new[] { "1.a", "2.c" }, Labels(items));
    }

    [Fact]
    public void Prune_NeverDeletesFilesOnDisk()
    {
        var kept = Entry("a", "a", 1920, 480);
        var gone = Entry("b", "b", 1920, 480, present: false);
        string sibling = Path.Combine(_dir, "unrelated.txt");
        File.WriteAllText(sibling, "keep");

        _ = ThemeListing.Build(new[] { kept, gone }, Landscape1920x480);

        Assert.True(File.Exists(kept.FilePath));
        Assert.True(File.Exists(sibling));
        Assert.False(File.Exists(gone.FilePath));
    }

    // ---- 4.6 per-device remembered selection ----

    private static IReadOnlyList<ThemeListItem> ThreeItems() => new[]
    {
        new ThemeListItem("a", "a", 1, "1.a"),
        new ThemeListItem("b", "b", 2, "2.b"),
        new ThemeListItem("c", "c", 3, "3.c"),
    };

    [Fact]
    public void Selection_RememberedHit_PicksRememberedTheme()
    {
        var result = ThemeSelection.Resolve(ThreeItems(), new RememberedTheme(2, "b"));

        Assert.NotNull(result.Selected);
        Assert.Equal("b", result.Selected!.ThemeId);
        Assert.False(result.IsEmpty);
        Assert.False(result.WriteBack);
    }

    [Fact]
    public void Selection_MissingTheme_FallsBackToFirst_AndWritesBack()
    {
        var result = ThemeSelection.Resolve(ThreeItems(), new RememberedTheme(5, "gone"));

        Assert.NotNull(result.Selected);
        Assert.Equal("a", result.Selected!.ThemeId);
        Assert.True(result.WriteBack);
    }

    [Fact]
    public void Selection_EmptyList_IsNullWithIsEmptyFlag()
    {
        var result = ThemeSelection.Resolve(Array.Empty<ThemeListItem>(), new RememberedTheme(1, "a"));

        Assert.Null(result.Selected);
        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void Selection_DuplicateNames_IndexDisambiguates()
    {
        var list = new[]
        {
            new ThemeListItem("first", "Same", 1, "1.Same"),
            new ThemeListItem("second", "Same", 2, "2.Same"),
        };

        var result = ThemeSelection.Resolve(list, new RememberedTheme(2, "Same"));

        Assert.NotNull(result.Selected);
        Assert.Equal("second", result.Selected!.ThemeId);
    }

    // ---- 4.4 per-device lists and selection; equal screen type shares one list ----

    [Fact]
    public void SharedList_EqualScreenType_YieldsSameOrder()
    {
        var entries = new[]
        {
            Entry("a", "a", 1920, 480),
            Entry("b", "b", 1920, 480),
        };

        var deviceOne = ThemeListing.Build(entries, new DevicePanel(1920, 480, 0));
        var deviceTwo = ThemeListing.Build(entries, new DevicePanel(1920, 480, 0));

        Assert.Equal(Labels(deviceOne), Labels(deviceTwo));
        Assert.Equal(2, deviceOne.Count);
    }

    [Fact]
    public void Selection_IsIndependentPerDevice_OnSharedList()
    {
        var list = ThreeItems();

        var deviceOne = ThemeSelection.Resolve(list, new RememberedTheme(2, "b"));
        var deviceTwo = ThemeSelection.Resolve(list, new RememberedTheme(3, "c"));
        var deviceOneAgain = ThemeSelection.Resolve(list, new RememberedTheme(2, "b"));

        Assert.Equal("b", deviceOne.Selected!.ThemeId);
        Assert.Equal("c", deviceTwo.Selected!.ThemeId);
        Assert.Equal("b", deviceOneAgain.Selected!.ThemeId);
        Assert.Equal(3, list.Count);
    }
}
