// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T208 RED: rail nav-button selection marker is 3x20, CornerRadius 1.5 (S41 3.08). XML scan of Views\RailView.xaml.
public class T208RailMarkerTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void T208_RailButtonMarker_Is3x20_Radius1_5()
    {
        var doc = XDocument.Load(Path.Combine(AppDir(), "Views", "RailView.xaml"));
        var marker = doc.Descendants().First(e => (string?)e.Attribute(X + "Name") == "Marker");
        Assert.Equal("3", (string?)marker.Attribute("Width"));
        Assert.Equal("20", (string?)marker.Attribute("Height"));
        Assert.Equal("1.5", (string?)marker.Attribute("CornerRadius"));
    }

    [Fact]
    public void T212_AllRailMarkers_Are3x20_Radius1_5()
    {
        var doc = XDocument.Load(Path.Combine(AppDir(), "Views", "RailView.xaml"));
        var markers = doc.Descendants().Where(e => (string?)e.Attribute(X + "Name") == "Marker").ToList();
        Assert.True(markers.Count >= 2);
        foreach (var marker in markers)
        {
            Assert.Equal("3", (string?)marker.Attribute("Width"));
            Assert.Equal("20", (string?)marker.Attribute("Height"));
            Assert.Equal("1.5", (string?)marker.Attribute("CornerRadius"));
        }
    }

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "OpenTurzx.App");
            if (Directory.Exists(app) && File.Exists(Path.Combine(app, "Views", "RailView.xaml"))) return app;
        }

        throw new FileNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }
}
