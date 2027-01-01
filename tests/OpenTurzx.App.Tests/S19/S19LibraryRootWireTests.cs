// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.S19;

// S19 1.2 / item 1: the library root comes from themes.libraryDir, not from <settingsDir>\themes.
public sealed class S19LibraryRootWireTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s19-root", Guid.NewGuid().ToString("N"));

    public S19LibraryRootWireTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void Resolve_UsesStoredLibraryDir()
    {
        string custom = Path.Combine(_dir, "my-lib");
        File.WriteAllText(Path.Combine(_dir, "settings.json"),
            "{\"schemaVersion\":1,\"themes\":{\"likes\":[],\"libraryDir\":" + System.Text.Json.JsonSerializer.Serialize(custom) + "}}");
        Assert.Equal(custom, LibraryPaths.Resolve(_dir));
        Assert.NotEqual(Path.Combine(_dir, "themes"), LibraryPaths.Resolve(_dir));
    }

    [Fact]
    public void Resolve_DefaultIsAppdataThemes_NotSettingsDirThemes()
    {
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX", "themes");
        // The test process redirects the default, so the shipped value is checked as the product defined it.
        Assert.Equal(expected, OpenTurzx.App.Tests.Guard.LibraryRootIsolation.ShippedDefault);
        Assert.Equal(OpenTurzx.Core.Library.LibraryFolders.DefaultThemesDir, LibraryPaths.Resolve(_dir));
    }
}
