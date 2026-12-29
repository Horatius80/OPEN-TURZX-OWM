// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.S19;

// S19 review fix A: vendor folders and nested destinations are rejected before anything is created.
public sealed class S19LibraryFolderServiceTests : IDisposable
{
    private sealed class NoRecycle : IRecycleSink { public void Recycle(string folderPath) { } }
    private sealed class Loc(string vendor) : IManufacturerThemeLocator { public IReadOnlyList<string> Find() => new[] { vendor }; }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s19-svc", Guid.NewGuid().ToString("N"));

    public S19LibraryFolderServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private LibraryFolderService Make(string vendor, string root, object? io = null)
    {
        var store = new SettingsStore(_dir);
        store.Load();
        return new LibraryFolderService(new ThemeLibrary(root, new NoRecycle()), store, new Loc(vendor), null!,
            () => throw new InvalidOperationException(), () => { }, Path.Combine(_dir, "a"), Path.Combine(_dir, "b"), io);
    }

    [Fact]
    public void Validate_VendorFolderOrInsideIt_Rejected_NothingWritten()
    {
        string vendor = Path.Combine(_dir, "vendor");
        Directory.CreateDirectory(vendor);
        var svc = Make(vendor, Path.Combine(_dir, "lib"));

        Assert.Equal("set.error.libdir", svc.Validate(vendor, mustExist: true));
        Assert.Equal("set.error.libdir", svc.Validate(Path.Combine(vendor, "new"), mustExist: false));
        Assert.Empty(Directory.GetFileSystemEntries(vendor));
    }

    [Fact]
    public void Validate_NestedInCurrentRoot_Rejected_NothingCreated()
    {
        string root = Path.Combine(_dir, "lib");
        Directory.CreateDirectory(root);
        var svc = Make(Path.Combine(_dir, "vendor"), root);
        string nested = Path.Combine(root, "x");

        Assert.Equal("set.error.libdir", svc.Validate(nested, mustExist: false));
        Assert.False(Directory.Exists(nested));
    }

    [Fact]
    public async Task S19Review_ImportAgain_WritesSettingsUnderSharedLock()
    {
        var io = new object();
        Directory.CreateDirectory(Path.Combine(_dir, "vendor"));
        var svc = Make(Path.Combine(_dir, "vendor"), Path.Combine(_dir, "lib"), io);
        Task<int> run;
#pragma warning disable xUnit1031 // deliberate blocking: await cannot sit inside lock
        lock (io)
        {
            run = Task.Run(() => svc.ImportAgainAsync());
            Assert.False(run.Wait(300)); // settings writer is held by someone else
        }
#pragma warning restore xUnit1031
        Assert.Equal(0, await run);
        Assert.Contains("autoImportDone", File.ReadAllText(Path.Combine(_dir, "settings.json")));
    }
}
