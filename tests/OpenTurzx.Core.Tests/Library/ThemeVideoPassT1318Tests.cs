// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json;
using OpenTurzx.Core.Library;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

public sealed class ThemeVideoPassT1318Tests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "t1318-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    [Fact]
    public void LocalizeAll_OneThemeFails_IsTraced_AndTheNextOneIsDone()
    {
        string library = Path.Combine(_base, "library");
        string vendor = Path.Combine(_base, "vendor");
        Directory.CreateDirectory(vendor);
        File.WriteAllBytes(Path.Combine(vendor, "2.mp4"), new byte[] { 1, 2, 3 });
        foreach (string id in new[] { "abc", "def" })
        {
            string folder = Path.Combine(library, id);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "theme.json"),
                "{\"canvas\":{\"width\":480,\"height\":1920},\"elements\":[{\"kind\":\"video\",\"externalPath\":"
                + JsonSerializer.Serialize(Path.Combine(_base, "gone", "2.mp4")) + "}]}");
        }
        int calls = 0;
        var localizer = new ThemeVideoLocalizer(Path.Combine(_base, "store"),
            () => ++calls == 1 ? throw new InvalidOperationException(_base) : new[] { vendor });
        using var trace = new TraceCapture();

        Assert.Equal(1, localizer.LocalizeAll(new ThemeLibrary(library)));

        Assert.Equal(2, calls);
        Assert.Contains("theme video not copied (", trace.Text);
        Assert.Contains("): InvalidOperationException", trace.Text);
        Assert.DoesNotContain(_base, trace.Text);
    }
}
