// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A17 (E21, E31) asset manager: same PNG twice = one asset + notice; 9000x9000 PNG refused; broken font refused;
// Remove disabled while used; RemoveUnused is one command; saved zip one entry per content hash.
// U04 (asset-import undo removes asset and zip entry on next save). RED in E2.
public sealed class AssetManagerTests
{
    [Fact]
    public void A17_SamePngTwice_OneAssetAndNotice()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme());
        var manager = new AssetManager(doc);

        AssetImportResult first = manager.Import("logo.png", AssetFixtures.PngA());
        AssetImportResult second = manager.Import("logo-again.png", AssetFixtures.PngA());

        Assert.Equal(AssetImportStatus.Added, first.Status);
        Assert.NotNull(first.AssetName);
        Assert.StartsWith("assets/", first.AssetName!);
        Assert.Equal(AssetImportStatus.Reused, second.Status);
        Assert.Equal(first.AssetName, second.AssetName);
        Assert.False(string.IsNullOrEmpty(second.Notice));
        Assert.Single(doc.Model.Assets);
        Assert.Equal(1, AssetFixtures.AssetEntryCount(EditorTestKit.SaveBytes(doc)));
    }

    [Fact]
    public void A17_SavedZip_OneEntryPerContentHash()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme());
        var manager = new AssetManager(doc);

        Assert.Equal(AssetImportStatus.Added, manager.Import("a.png", AssetFixtures.PngA()).Status);
        Assert.Equal(AssetImportStatus.Added, manager.Import("b.png", AssetFixtures.PngB()).Status);
        Assert.Equal(AssetImportStatus.Reused, manager.Import("c.png", AssetFixtures.PngA()).Status);

        Assert.Equal(2, AssetFixtures.AssetCount(doc.Model.Assets));
        Assert.Equal(2, AssetFixtures.AssetEntryCount(EditorTestKit.SaveBytes(doc)));
    }

    [Fact]
    public void A17_Import9000x9000Png_RefusedAndNothingAdded()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme());
        var manager = new AssetManager(doc);
        Assert.Equal(AssetImportStatus.Added, manager.Import("logo.png", AssetFixtures.PngA()).Status);
        int before = AssetFixtures.AssetCount(doc.Model.Assets);
        Assert.Equal(1, before);

        AssetImportResult big = manager.Import("huge.png", AssetFixtures.PngHeaderOnly(9000, 9000));

        Assert.Equal(AssetImportStatus.Refused, big.Status);
        Assert.False(string.IsNullOrEmpty(big.Error));
        Assert.Equal(before, AssetFixtures.AssetCount(doc.Model.Assets));
    }

    [Fact]
    public void A17_BrokenFont_RefusedAndNothingAdded()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme());
        var manager = new AssetManager(doc);
        Assert.Equal(AssetImportStatus.Added, manager.Import("logo.png", AssetFixtures.PngA()).Status);
        int before = AssetFixtures.AssetCount(doc.Model.Assets);

        AssetImportResult font = manager.Import("broken.ttf", AssetFixtures.BrokenFont());

        Assert.Equal(AssetImportStatus.Refused, font.Status);
        Assert.False(string.IsNullOrEmpty(font.Error));
        Assert.Equal(before, AssetFixtures.AssetCount(doc.Model.Assets));
    }

    [Fact]
    public void A17_RemoveDisabledWhileUsed()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme(AssetFixtures.Image("img1", "assets/logo.png")),
            ("assets/logo.png", AssetFixtures.PngA()));
        var manager = new AssetManager(doc);

        Assert.Equal(new[] { "img1" }, manager.UsedBy("assets/logo.png"));
        Assert.False(manager.CanRemove("assets/logo.png"));
        Assert.False(manager.Remove("assets/logo.png"));
        Assert.True(doc.Model.Assets.ContainsKey("assets/logo.png"));
    }

    [Fact]
    public void A17_RemoveUnused_IsOneCommand()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme(AssetFixtures.Image("img1", "assets/logo.png")),
            ("assets/logo.png", AssetFixtures.PngA()),
            ("assets/spare.png", AssetFixtures.PngB()),
            ("assets/spare2.png", AssetFixtures.Png(2, 2, 0x40)));
        Assert.Equal(3, AssetFixtures.AssetCount(doc.Model.Assets));
        var manager = new AssetManager(doc);

        int removed = manager.RemoveUnused();

        Assert.Equal(2, removed);
        Assert.Single(doc.Model.Assets);
        Assert.True(doc.Model.Assets.ContainsKey("assets/logo.png"));
        Assert.True(doc.History.Undo());
        Assert.Equal(3, AssetFixtures.AssetCount(doc.Model.Assets));
        Assert.False(doc.History.Undo());
    }

    [Fact]
    public void U04_UndoAssetImport_RemovesAssetAndZipEntryOnNextSave()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme());
        var manager = new AssetManager(doc);

        AssetImportResult added = manager.Import("logo.png", AssetFixtures.PngA());
        Assert.Equal(AssetImportStatus.Added, added.Status);
        Assert.NotNull(added.AssetName);
        string name = added.AssetName!;
        Assert.True(doc.Model.Assets.ContainsKey(name));

        Assert.True(doc.History.Undo());

        Assert.False(doc.Model.Assets.ContainsKey(name));
        Assert.DoesNotContain(name, AssetFixtures.ZipEntryNames(EditorTestKit.SaveBytes(doc)));
        Assert.Equal(0, AssetFixtures.AssetEntryCount(EditorTestKit.SaveBytes(doc)));
    }
}
