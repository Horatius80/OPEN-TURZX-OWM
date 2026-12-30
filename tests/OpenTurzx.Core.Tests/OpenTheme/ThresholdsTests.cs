// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

public sealed class ThresholdsTests
{
    [Fact]
    public void ResolveColor_SwitchesAtWarnAndCritThresholds()
    {
        var th = new OpenThresholds { WarnAt = 70, WarnColor = "#F5AF32", CritAt = 85, CritColor = "#E85656" };
        Assert.Null(th.ResolveColor(0.39));
        Assert.Null(th.ResolveColor(0.699));
        Assert.Equal("#F5AF32", th.ResolveColor(0.70));
        Assert.Equal("#F5AF32", th.ResolveColor(0.84));
        Assert.Equal("#E85656", th.ResolveColor(0.85));
        Assert.Equal("#E85656", th.ResolveColor(1.00));
    }

    [Fact]
    public void OpenThemeRoundTrip_PreservesBarAndRingThresholds()
    {
        var bar = (OpenBarElement)OpenThemeLoader.CreateDefault("bar", "b1")!;
        bar.Thresholds = new OpenThresholds { WarnAt = 65, WarnColor = "#FFA500", CritAt = 82, CritColor = "#FF3333" };
        var ring = (OpenRingElement)OpenThemeLoader.CreateDefault("ring", "r1")!;
        ring.Thresholds = new OpenThresholds { WarnAt = 75, WarnColor = "#FFCC00", CritAt = 90, CritColor = "#EE2222" };

        var doc = new OpenThemeDocument
        {
            Name = "ThresholdsTest",
            Canvas = new OpenCanvas { Width = 480, Height = 1920 },
            Elements = new List<OpenElement> { bar, ring }
        };
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ms.Position = 0;
        var loaded = OpenThemeLoader.Load(ms);
        var lb = Assert.IsType<OpenBarElement>(loaded.Elements[0]);
        var lr = Assert.IsType<OpenRingElement>(loaded.Elements[1]);
        Assert.NotNull(lb.Thresholds);
        Assert.Equal(65, lb.Thresholds!.WarnAt);
        Assert.Equal("#FFA500", lb.Thresholds.WarnColor);
        Assert.Equal(82, lb.Thresholds.CritAt);
        Assert.Equal("#FF3333", lb.Thresholds.CritColor);
        Assert.NotNull(lr.Thresholds);
        Assert.Equal(75, lr.Thresholds!.WarnAt);
        Assert.Equal("#EE2222", lr.Thresholds.CritColor);
    }
}
