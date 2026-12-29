// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T206 RED: light rail gradient bottom stop must be #A989CF (S41 3.03), not #A789CF. XML scan of Themes\Light.xaml.
public class T206RailColorTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void T206_LightRailBottom_IsA989CF()
    {
        var doc = XDocument.Load(Path.Combine(AppDir(), "Themes", "Light.xaml"));
        var el = doc.Root!.Elements().FirstOrDefault(e => (string?)e.Attribute(X + "Key") == "Rail.Bottom");
        Assert.NotNull(el);
        Assert.Equal("#FFA989CF", el!.Value.Trim(), ignoreCase: true);
    }

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "OpenTurzx.App");
            if (Directory.Exists(app) && File.Exists(Path.Combine(app, "Themes", "Light.xaml"))) return app;
        }

        throw new FileNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }
}
