// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTurzx.Core.Library;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

public sealed class ThemeLibraryRetryT1307Tests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "t1307-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;

    public ThemeLibraryRetryT1307Tests()
    {
        _root = Path.Combine(_base, "library");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    [Fact]
    public void Rescan_LockedFile_IsTriedAgain_AndABadFileOnlyOnce()
    {
        string file = Path.Combine(_root, "a.turtheme");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4 });
        var lib = new ThemeLibrary(_root);

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Single(lib.Rescan().Errors);

        Assert.Single(lib.Rescan().Errors);
        Assert.Empty(lib.Rescan().Errors);
    }

    [Fact]
    public void LocalizeAll_WriteFailure_IsTraced_WithThemeIdAndTypeOnly()
    {
        string folder = Path.Combine(_root, "abc");
        Directory.CreateDirectory(folder);
        string video = Path.Combine(_base, "vendor", "2.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(video)!);
        File.WriteAllBytes(video, new byte[] { 1, 2, 3 });
        string json = Path.Combine(folder, "theme.json");
        File.WriteAllText(json, "{\"canvas\":{\"width\":480,\"height\":1920},\"elements\":[{\"kind\":\"video\",\"externalPath\":"
            + JsonSerializer.Serialize(video) + "}]}");
        Directory.CreateDirectory(json + ".tmp"); // the rewrite of theme.json cannot start
        var localizer = new ThemeVideoLocalizer(Path.Combine(_base, "store"), () => Array.Empty<string>());
        using var trace = new TraceCapture();

        Assert.Equal(0, localizer.LocalizeAll(new ThemeLibrary(_root)));

        Assert.Contains("Warning: 0 : theme video not copied (abc): UnauthorizedAccessException", trace.Text);
        Assert.DoesNotContain(_base, trace.Text);
    }
}
