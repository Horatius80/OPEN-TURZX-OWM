// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

public class ThemeVideoNameTests
{
    private static OpenThemeDocument Theme(string source, byte[]? data = null)
    {
        var doc = new OpenThemeDocument { Name = "t", Canvas = new OpenCanvas { Width = 1920, Height = 480 } };
        doc.Elements = new OpenElement[] { new OpenVideoElement { Visible = true, Source = source, Fit = "fill" } };
        if (data is not null) doc.Assets = new Dictionary<string, byte[]> { [source] = data };
        return doc;
    }

    private static string PanelName(string file) => ThemeVideoResolver.VideoName(Theme(file))!;

    private static int LongestUploadPath(string name) =>
        new[] { false, true }.SelectMany(w => new[] { false, true }.Select(sd => DeviceVideoPaths.UploadTarget(w, name, sd)))
            .Max(p => Encoding.UTF8.GetByteCount(p));

    private static void AssertSafe(string name) =>
        Assert.Matches("^[A-Za-z0-9_-]+\\.mp4$", name);

    [Theory]
    [InlineData("clip.mp4")]
    [InlineData("My clip (2) v1.5.MP4")]
    public void PlainAsciiName_Unchanged(string file) => Assert.Equal(file, PanelName(file));

    [Fact]
    public void PlainAsciiName_AtLimit_Unchanged()
    {
        string file = new string('a', 214) + ".mp4";
        Assert.Equal(file, PanelName(file));
    }

    [Fact]
    public void AccentedName_SafeStableAndDistinct()
    {
        string a = PanelName("žluťoučký.mp4"), b = PanelName("zluťoučký.mp4"), c = PanelName("žlutoučký.mp4");
        AssertSafe(a);
        Assert.Equal(a, PanelName("žluťoučký.mp4"));
        Assert.Equal(3, new HashSet<string> { a, b, c }.Count);
    }

    [Fact]
    public void LongName_FitsUploadCommand()
    {
        string a = PanelName(new string('a', 300) + "1.mp4"), b = PanelName(new string('a', 300) + "2.mp4");
        AssertSafe(a);
        Assert.NotEqual(a, b);
        // The create command carries the path plus 4 length bytes in a 240-byte payload.
        Assert.True(LongestUploadPath(a) <= 236);
    }

    [Fact]
    public void Resolve_UsesSameNameAsVideoName()
    {
        var theme = Theme("Čeština.mp4", new byte[] { 1, 2, 3 });
        Assert.Equal(ThemeVideoResolver.VideoName(theme), ThemeVideoResolver.Resolve(theme)!.Value.Name);
        AssertSafe(ThemeVideoResolver.Resolve(theme)!.Value.Name);
    }

    [Fact]
    public void Resolve_FindsAccentedFileOnDisk_AndReturnsPanelName()
    {
        string root = Directory.CreateTempSubdirectory("otx-vname").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "Čeština.mp4"), new byte[] { 1, 2, 3 });
            var theme = Theme("Čeština.mp4");
            var clip = ThemeVideoResolver.Resolve(theme, new[] { root });
            Assert.NotNull(clip);
            Assert.Equal(ThemeVideoResolver.VideoName(theme), clip!.Value.Name);

            theme = Theme("x.mp4");
            ((OpenVideoElement)theme.Elements[0]).ExternalPath = Path.Combine(root, "Čeština.mp4");
            Assert.Equal(PanelName("Čeština.mp4"), ThemeVideoResolver.Resolve(theme)!.Value.Name);
        }
        finally { Directory.Delete(root, true); }
    }
}
