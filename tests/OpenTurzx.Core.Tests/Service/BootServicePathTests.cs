// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class BootServicePathTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-bootpath-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static bool IsZ(string root) => root.StartsWith("Z", StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData(@"D:\Apps\OpenTURZX\OpenTURZX.exe")]
    [InlineData(@"c:\x.exe")]
    public void LocalDrivePath_IsAccepted(string path)
    {
        Assert.True(BootServiceProtocol.IsLocalAppPathAllowed(path, IsZ));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("OpenTURZX.exe")]
    [InlineData(@".\x.exe")]
    [InlineData(@"\folder\x.exe")]
    [InlineData("C:foo.exe")]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData("//server/share/app.exe")]
    [InlineData(@"\\?\C:\app.exe")]
    [InlineData(@"\\.\C:\app.exe")]
    [InlineData(@"Z:\app.exe")]
    public void OtherPath_IsRejected(string? path)
    {
        Assert.False(BootServiceProtocol.IsLocalAppPathAllowed(path, IsZ));
    }

    [Fact]
    public void WithoutDriveCheck_MappedLetterIsAccepted()
    {
        Assert.True(BootServiceProtocol.IsLocalAppPathAllowed(@"Z:\app.exe"));
    }

    [Fact]
    public void NetworkCheck_ReceivesDriveRoot()
    {
        var roots = new List<string>();
        BootServiceProtocol.IsLocalAppPathAllowed(@"D:\Apps\OpenTURZX\OpenTURZX.exe", r => { roots.Add(r); return false; });
        Assert.Equal(new[] { @"D:\" }, roots);
    }

    [Fact]
    public void RejectedStoredPath_IsNeverProbed()
    {
        var store = new BootDisplayConfigStore(Path.Combine(_dir, "boot-display.json"));
        store.UpsertApp("S-1-5-21-USER-A", @"\\server\share\OpenTURZX.exe");
        store.UpsertApp("S-1-5-21-USER-B", @"D:\Apps\OpenTURZX\OpenTURZX.exe");

        var probed = new List<string>();
        store.AnyRegisteredAppExists(p => BootServiceProtocol.IsLocalAppPathAllowed(p, IsZ) && Record(probed, p));

        Assert.Equal(new[] { @"D:\Apps\OpenTURZX\OpenTURZX.exe" }, probed);
    }

    private static bool Record(List<string> probed, string path)
    {
        probed.Add(path);
        return false;
    }
}
