// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T918: the production rasterizer draws a missing vendor font with its registered substitute.
// The substitute fonts are local fonts renamed in a temp root; nothing is added to the repo.
[Collection("Views")]
public sealed class T918SubstituteRenderTests : IDisposable
{
    private const string Text = "GPU 1888 Wag";
    private const uint White = 0xFFFFFFFF;
    private const string Unknown = "No Such Font 918";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "otx-t918-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _registered = new();
    private readonly WpfTextRasterizer _rasterizer = new();

    public void Dispose()
    {
        _rasterizer.Dispose();
        foreach (string family in _registered) WpfFontCatalog.AssetFamilies.TryRemove(family, out _);
        if (!Directory.Exists(_root)) return;
        try { Directory.Delete(_root, true); }
        // WPF may still map a font file it has opened.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("temp font root not removed: " + ex.Message);
        }
    }

    // Same length, so every offset in the font stays valid. A missing source font throws.
    private void Register(string source, string oldName, string newName, string family)
    {
        Assert.Equal(oldName.Length, newName.Length);
        byte[] font = File.ReadAllBytes(source);
        foreach (Encoding enc in new[] { Encoding.BigEndianUnicode, Encoding.ASCII })
        {
            byte[] from = enc.GetBytes(oldName), to = enc.GetBytes(newName);
            for (int i = 0; i <= font.Length - from.Length; i++)
                if (font.AsSpan(i, from.Length).SequenceEqual(from)) to.CopyTo(font, i);
        }
        string dir = Path.Combine(_root, family);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a.ttf"), font);
        _registered.Add(family);
        Assert.True(new WpfFontCatalog(_root).IsInstalled(family));
        Assert.True(WpfFontCatalog.AssetFamilies.ContainsKey(family));
    }

    private void RegisterRussoOne() => Register(SourceFont(), "Audiowide", "Russo One", "Russo One");

    private void RegisterBarlowBold() => Register("C:/Windows/Fonts/tahomabd.ttf", "Tahoma", "Barlow", "Barlow Bold");

    private static string SourceFont()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string file = Path.Combine(dir.FullName, "src", "OpenTurzx.App", "Assets", "Fonts", "Audiowide-Regular.ttf");
            if (File.Exists(file)) return file;
        }
        throw new FileNotFoundException("Audiowide-Regular.ttf");
    }

    private Bgra32Image? Draw(string family, bool bold) => _rasterizer.Draw(Text, family, 32, White, bold);

    private Bgra32Image? Anchored(string family, bool bold) => _rasterizer.DrawAnchored(Text, family, 32, White, bold, "left");

    // The frame path: DrawAnchored, else Draw.
    private Bgra32Image Frame(string family, bool bold)
    {
        Bgra32Image? layer = Anchored(family, bold) ?? Draw(family, bold);
        Assert.NotNull(layer);
        return layer!;
    }

    private static void AssertSame(Bgra32Image? expected, Bgra32Image? actual)
    {
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.Equal((expected!.Width, expected.Height, expected.OriginX, expected.OriginY),
            (actual!.Width, actual.Height, actual.OriginX, actual.OriginY));
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    private static void AssertDifferent(Bgra32Image a, Bgra32Image b) =>
        Assert.False(a.Width == b.Width && a.Height == b.Height && a.Pixels.AsSpan().SequenceEqual(b.Pixels));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingVendorFont_IsDrawnWithRegisteredSubstitute(bool bold)
    {
        Bgra32Image without = Frame("RACE SPACE", bold);

        RegisterRussoOne();

        AssertSame(Draw("Russo One", bold), Draw("RACE SPACE", bold));
        AssertSame(Frame("Russo One", bold), Frame("RACE SPACE", bold));
        AssertDifferent(without, Frame("RACE SPACE", bold));
        AssertDifferent(without, Draw("RACE SPACE", bold)!);
    }

    [Fact]
    public void MissingVendorFont_DrawAnchoredUsesSubstitute()
    {
        RegisterRussoOne();

        AssertSame(Anchored("Russo One", false), Anchored("RACE SPACE", false));
    }

    // A style suffix of "GeForce": some machines have a system font named plain "GeForce".
    private const string Vendor = "GeForce 918";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FaceQualifiedSubstitute_DrawsTheRealFace(bool bold)
    {
        // The default font, per path: an unresolved face would fall back to it on both sides.
        Bgra32Image drawDefault = Draw(Unknown, bold)!;
        Bgra32Image frameDefault = Frame(Unknown, bold);

        RegisterBarlowBold();

        // The reference is the patched face itself, asked for by its registered name.
        AssertSame(Draw("Barlow Bold", bold), Draw(Vendor, bold));
        AssertSame(Frame("Barlow Bold", bold), Frame(Vendor, bold));
        AssertDifferent(drawDefault, Draw(Vendor, bold)!);
        AssertDifferent(frameDefault, Frame(Vendor, bold));
    }

    [Theory]
    [InlineData("Tahoma")]
    [InlineData(Unknown)]
    public void RenderFamily_InstalledOrUnknownFamily_IsUnchanged(string family) =>
        Assert.Equal(family, WpfFontCatalog.RenderFamily(family));

    [Fact]
    public void RenderFamily_InstalledVendorFont_WinsOverAvailableSubstitute()
    {
        // RenderFamily reads only the key, so no font file is needed.
        WpfFontCatalog.AssetFamilies["Barlow SemiBold"] = new Uri(_root + Path.DirectorySeparatorChar);
        _registered.Add("Barlow SemiBold");
        Assert.True(new WpfFontCatalog(_root).IsInstalled("Bahnschrift"));

        Assert.Equal("Barlow SemiBold", WpfFontCatalog.RenderFamily("Bahnschrift 918"));
        Assert.Equal("Bahnschrift", WpfFontCatalog.RenderFamily("Bahnschrift"));
    }

    [Fact]
    public void AssetUnderVendorName_WinsOverSubstitute()
    {
        RegisterBarlowBold();
        Register("C:/Windows/Fonts/trebuc.ttf", "Trebuchet MS", "GeForce 9180", "GeForce 9180");

        AssertSame(Draw("Trebuchet MS", false), Draw("GeForce 9180", false));
        AssertSame(Anchored("Trebuchet MS", false), Anchored("GeForce 9180", false));
    }
}
