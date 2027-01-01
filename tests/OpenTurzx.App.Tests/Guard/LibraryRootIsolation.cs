// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Runtime.CompilerServices;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Library;
using Xunit;

namespace OpenTurzx.App.Tests.Guard;

// App tests must never write themes into the user's real library.
public sealed class LibraryRootIsolation
{
    // The product's own default, read before the redirect.
    internal static string ShippedDefault { get; private set; } = string.Empty;

    [ModuleInitializer]
    internal static void Isolate()
    {
        ShippedDefault = LibraryFolders.DefaultThemesDir;
        typeof(LibraryFolders).GetProperty(nameof(LibraryFolders.DefaultThemesDir))!
            .SetValue(null, Path.Combine(Path.GetTempPath(), "OpenTURZX-tests", Guid.NewGuid().ToString("N"), "themes"));
    }

    [Fact]
    public void DefaultLibraryRoot_InTheTestProcess_IsNotUnderTheUsersAppData()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + Path.DirectorySeparatorChar;
        string settingsDir = Path.Combine(Path.GetTempPath(), "OpenTURZX-tests", Guid.NewGuid().ToString("N"), "settings");

        string root = Path.GetFullPath(LibraryPaths.Resolve(settingsDir));

        Assert.False(root.StartsWith(appData, StringComparison.OrdinalIgnoreCase), root);
    }
}
