// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

public class DeviceFileOpsAdapterTests
{
    private sealed class FakeLink : IDeviceFileLink, IDeviceIdentity
    {
        public string? PanelName { get; set; }
        public string? RomVersion => null;
        public string HandshakeText { get; set; } = string.Empty;
        // Per-folder list result (a null value = no reply); unset folders list one file.
        public Dictionary<string, string[]?> Lists { get; } = new();
        public string? FailDelete { get; set; }
        public List<string> Calls { get; } = new();
        // When set, every call is recorded and then throws this exception (transport failure / disconnect).
        public Exception? Throw;
        public DeviceFileOutcome UploadOutcome { get; set; } = DeviceFileOutcome.Ok;
        // When set, the upload stays pending until this completes.
        public TaskCompletionSource<DeviceFileOutcome>? Pending;
        private void Record(string call) { Calls.Add(call); if (Throw is not null) throw Throw; }
        public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct)
        {
            if (Throw is not null) throw Throw;
            return Task.FromResult<StorageInfo?>(new StorageInfo(100, 10, 90, 0, 0, 0));
        }
        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) { Record("list:" + folder); return Task.FromResult<IReadOnlyList<string>?>(Lists.TryGetValue(folder, out var names) ? names : new[] { "a.mp4" }); }
        public Task<bool> DeleteAsync(string path, CancellationToken ct) { Record("delete:" + path); return Task.FromResult(FailDelete is null || !path.EndsWith(FailDelete, StringComparison.Ordinal)); }
        public Task<long> SizeAsync(string path, CancellationToken ct) => Task.FromResult(0L);
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) { Record("upload:" + path + ":" + data.Length); return Pending?.Task ?? Task.FromResult(UploadOutcome); }
        public List<bool> Purge { get; } = new();
        public DeviceFit? Fit { get; set; }
        public List<(string Path, long Length)> FitCalls { get; } = new();
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, bool allowPurge, CancellationToken ct) { Purge.Add(allowPurge); return UploadAsync(path, data, ct); }
        public Task<DeviceFit?> QueryFitAsync(string path, long length, CancellationToken ct)
        {
            FitCalls.Add((path, length));
            if (Throw is not null) throw Throw;
            return Task.FromResult(Fit);
        }
        public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct) { Record("video:" + path); return Task.FromResult(true); }
        public Task<bool> PlayImageAsync(string path, CancellationToken ct) { Record("image:" + path); return Task.FromResult(true); }
        public bool StopOk { get; set; } = true;
        public bool StopThrows { get; set; } = true;
        public Task<bool> StopAsync(CancellationToken ct) { Calls.Add("stop"); if (StopThrows && Throw is not null) throw Throw; return Task.FromResult(StopOk); }
    }

    [Fact]
    public async Task Calls_MapRootsToDevicePathsAndReachTheLink()
    {
        var link = new FakeLink();
        var ops = new DeviceFileOpsAdapter(id => id == "d1" ? link : null);
        var tmp = Path.Combine(Path.GetTempPath(), "dfo-test.mp4");
        File.WriteAllBytes(tmp, new byte[7]);

        Assert.Equal(new[] { "a.mp4" }, await ops.ListAsync("d1", @"internal\Video\"));
        Assert.True(await ops.UploadAsync("d1", @"internal\Video\", tmp));
        Assert.True(await ops.DeleteAsync("d1", @"Karta SD\Video\", "x.mp4"));
        Assert.True(await ops.PlayAsync("d1", @"internal\Video\", "a.mp4"));
        Assert.True(await ops.PlayAsync("d1", @"internal\Image\", "p.png"));
        await ops.StopAsync("d1");
        var s = await ops.ReadStorageAsync("d1");

        Assert.Equal(new[] { "list:/mnt/UDISK/video/", "upload:/mnt/UDISK/video/dfo-test.mp4:7", "delete:/mnt/SDCARD/video/x.mp4",
            "stop", "video:/mnt/UDISK/video/a.mp4", "image:/mnt/UDISK/img/p.png", "stop" }, link.Calls);
        Assert.Equal(100 * 1024, s!.InternalTotal);
        File.Delete(tmp);
    }

    // A link that does not supply a handshake text.
    private sealed class BareLink : IDeviceFileLink
    {
        public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct) => Task.FromResult<StorageInfo?>(new StorageInfo(100, 10, 90, 0, 0, 0));
        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<long> SizeAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> PlayImageAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> StopAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ReadStorage_PassesDeviceFreeSpaceFieldsInBytes()
    {
        var s = await new DeviceFileOpsAdapter(_ => new FakeLink()).ReadStorageAsync("d1");

        Assert.Equal(90 * 1024, s!.InternalFree);
        Assert.Equal(0, s.SdFree);
    }

    [Fact]
    public async Task ReadStorage_RomTextIsTheHandshakeText()
    {
        var link = new FakeLink { HandshakeText = "chs_88inch.dev1_rom1.90" };
        var s = await new DeviceFileOpsAdapter(_ => link).ReadStorageAsync("d1");

        Assert.Equal("chs_88inch.dev1_rom1.90", s!.RomText);
    }

    [Fact]
    public async Task ReadStorage_LinkWithoutHandshakeText_RomTextIsEmpty()
    {
        var s = await new DeviceFileOpsAdapter(_ => new BareLink()).ReadStorageAsync("d1");

        Assert.Equal(string.Empty, s!.RomText);
    }

    [Fact]
    public async Task NoLink_FailsWithoutThrowing()
    {
        var ops = new DeviceFileOpsAdapter(_ => null);
        Assert.Null(await ops.ReadStorageAsync("d"));
        Assert.Empty(await ops.ListAsync("d", @"internal\Video\"));
        Assert.False(await ops.UploadAsync("d", @"internal\Video\", "x.mp4"));
        Assert.False(await ops.DeleteAsync("d", @"internal\Video\", "x"));
        Assert.False(await ops.PlayAsync("d", @"internal\Video\", "x.mp4"));
        await ops.StopAsync("d");
    }

    [Fact]
    public async Task TransportThrows_ListReturnsEmpty()
    {
        var link = new FakeLink { Throw = new IOException("transport lost") };
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.Empty(await ops.ListAsync("d1", @"internal\Video\"));
        Assert.Equal(new[] { "list:/mnt/UDISK/video/" }, link.Calls);
    }

    [Fact]
    public async Task TransportThrows_DeleteAndPlayReturnFalse()
    {
        var link = new FakeLink { Throw = new ObjectDisposedException("link"), StopThrows = false };
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.False(await ops.DeleteAsync("d1", @"Karta SD\Video\", "x.mp4"));
        Assert.False(await ops.PlayAsync("d1", @"internal\Video\", "a.mp4"));
        Assert.False(await ops.PlayAsync("d1", @"internal\Image\", "p.png"));
        Assert.Equal(new[] { "delete:/mnt/SDCARD/video/x.mp4", "stop", "video:/mnt/UDISK/video/a.mp4", "image:/mnt/UDISK/img/p.png" }, link.Calls);
    }

    [Fact]
    public async Task TransportThrows_UploadReturnsFalse()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "dfo-throw.mp4");
        File.WriteAllBytes(tmp, new byte[3]);
        try
        {
            var link = new FakeLink { Throw = new OperationCanceledException("cancelled by disconnect") };
            var ops = new DeviceFileOpsAdapter(_ => link);
            Assert.False(await ops.UploadAsync("d1", @"internal\Video\", tmp));
            Assert.Equal(new[] { "upload:/mnt/UDISK/video/dfo-throw.mp4:3" }, link.Calls);
        }
        finally { File.Delete(tmp); }
    }

    [Fact]
    public async Task UploadMissingLocalFile_ReturnsFalse_NoLinkCall()
    {
        var link = new FakeLink();
        var ops = new DeviceFileOpsAdapter(_ => link);
        var missing = Path.Combine(Path.GetTempPath(), "dfo-missing-" + Guid.NewGuid().ToString("N") + ".mp4");
        Assert.False(await ops.UploadAsync("d1", @"internal\Video\", missing));
        Assert.DoesNotContain(link.Calls, c => c.StartsWith("upload", StringComparison.Ordinal));
        Assert.Empty(link.Calls);
    }

    [Fact]
    public async Task TransportThrows_ReadStorageNullAndStopNoThrow()
    {
        var link = new FakeLink { Throw = new IOException("transport lost") };
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.Null(await ops.ReadStorageAsync("d1"));
        await ops.StopAsync("d1");
        Assert.Contains("stop", link.Calls);
    }

    [Fact]
    public async Task DisconnectBetweenSupportCheckAndOp_FailsWithoutThrowing()
    {
        var link = new FakeLink();
        int lookups = 0;
        var ops = new DeviceFileOpsAdapter(_ => lookups++ == 0 ? link : null);
        Assert.True(ops.IsSupported("d1"));
        var tmp = Path.Combine(Path.GetTempPath(), "dfo-disc.mp4");
        File.WriteAllBytes(tmp, new byte[2]);
        try
        {
            Assert.False(await ops.UploadAsync("d1", @"internal\Video\", tmp));
            Assert.Empty(await ops.ListAsync("d1", @"internal\Video\"));
            Assert.False(await ops.PlayAsync("d1", @"internal\Video\", "a.mp4"));
        }
        finally { File.Delete(tmp); }
        Assert.Empty(link.Calls);
    }

    [Theory]
    [InlineData(DeviceFileOutcome.StorageFailed)]
    [InlineData(DeviceFileOutcome.TooLarge)]
    [InlineData(DeviceFileOutcome.NoRoom)]
    [InlineData(DeviceFileOutcome.StopFailed)]
    [InlineData(DeviceFileOutcome.CreateFailed)]
    [InlineData(DeviceFileOutcome.NoCompletion)]
    [InlineData(DeviceFileOutcome.SizeMismatch)]
    [InlineData(DeviceFileOutcome.Failed)]
    public async Task UploadNonOk_ReturnsFalse(DeviceFileOutcome outcome)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "dfo-nonok.mp4");
        File.WriteAllBytes(tmp, new byte[4]);
        try
        {
            var link = new FakeLink { UploadOutcome = outcome };
            var ops = new DeviceFileOpsAdapter(_ => link);
            Assert.False(await ops.UploadAsync("d1", @"internal\Video\", tmp));
            Assert.Equal(new[] { "upload:/mnt/UDISK/video/dfo-nonok.mp4:4" }, link.Calls);
        }
        finally { File.Delete(tmp); }
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".pdf")]
    [InlineData(".mp4.txt")]
    [InlineData("")]
    public async Task UploadUnknownType_ReturnsFalse_NoLinkCall(string ext)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "dfo-unknown-" + Guid.NewGuid().ToString("N") + ext);
        File.WriteAllBytes(tmp, new byte[2]);
        try
        {
            var link = new FakeLink();
            var ops = new DeviceFileOpsAdapter(_ => link);
            Assert.False(await ops.UploadAsync("d1", @"internal\Video\", tmp));
            Assert.Empty(link.Calls);
        }
        finally { File.Delete(tmp); }
    }

    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".BMP")]
    [InlineData(".mp4")]
    [InlineData(".gif")]
    [InlineData(".h264")]
    public async Task UploadKnownType_ReachesLink(string ext)
    {
        var name = "dfo-known-" + Guid.NewGuid().ToString("N") + ext;
        var tmp = Path.Combine(Path.GetTempPath(), name);
        File.WriteAllBytes(tmp, new byte[2]);
        try
        {
            var link = new FakeLink();
            var ops = new DeviceFileOpsAdapter(_ => link);
            Assert.True(await ops.UploadAsync("d1", @"internal\Image\", tmp));
            Assert.Equal(new[] { "upload:/mnt/UDISK/img/" + name + ":2" }, link.Calls);
        }
        finally { File.Delete(tmp); }
    }

    [Theory]
    [InlineData(@"internal\Video\", "a.mp4", "/mnt/UDISK/video/a.mp4", true)]
    [InlineData(@"Karta SD\Video\", "a.mp4", "/mnt/SDCARD/video/a.mp4", true)]
    [InlineData(@"internal\Video\", "a.h264", "/mnt/UDISK/video/a.h264", true)]
    [InlineData(@"internal\Video\", "a.mp4", "/mnt/UDISK/video/a.mp4", false)]
    public async Task PlayVideo_StopsBeforePlay(string root, string name, string path, bool stopOk)
    {
        var link = new FakeLink { StopOk = stopOk };
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.True(await ops.PlayAsync("d1", root, name));
        Assert.Equal(new[] { "stop", "video:" + path }, link.Calls);
    }

    [Fact]
    public async Task PlayVideo_StopThrows_ReturnsFalse_NoPlay()
    {
        var link = new FakeLink { Throw = new IOException("transport lost") };
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.False(await ops.PlayAsync("d1", @"internal\Video\", "a.mp4"));
        Assert.Equal(new[] { "stop" }, link.Calls);
    }

    [Fact]
    public async Task PlayImage_DoesNotStopInAdapter()
    {
        var link = new FakeLink();
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.True(await ops.PlayAsync("d1", @"internal\Image\", "p.png"));
        Assert.Equal(new[] { "image:/mnt/UDISK/img/p.png" }, link.Calls);
    }

    [Fact]
    public async Task UnknownRoot_NoLinkCall()
    {
        var link = new FakeLink();
        var ops = new DeviceFileOpsAdapter(_ => link);
        Assert.Empty(await ops.ListAsync("d1", @"Nope\"));
        Assert.False(await ops.DeleteAsync("d1", @"Nope\", "x.mp4"));
        Assert.False(await ops.PlayAsync("d1", @"Nope\", "x.mp4"));
        Assert.Empty(link.Calls);
    }

    private const string Sd = "/mnt/SDCARD/video/";
    private const string Internal = "/mnt/UDISK/video/";

    private static IDeviceFileOps Ops(FakeLink? link) => new DeviceFileOpsAdapter(_ => link);

    [Fact]
    public async Task ClearCache_NoLink_ReturnsFalse() => Assert.False(await Ops(null).ClearCacheAsync("d"));

    [Fact]
    public async Task ClearCache_StopFails_DeletesNothing()
    {
        var link = new FakeLink { StopOk = false };
        Assert.False(await Ops(link).ClearCacheAsync("d1"));
        Assert.Equal(new[] { "stop" }, link.Calls);
    }

    [Fact]
    public async Task ClearCache_EmptyFolders_ReturnsTrue()
    {
        var link = new FakeLink { Lists = { [Sd] = Array.Empty<string>(), [Internal] = Array.Empty<string>() } };
        Assert.True(await Ops(link).ClearCacheAsync("d1"));
        Assert.Equal(new[] { "stop", "list:" + Sd, "list:" + Internal }, link.Calls);
    }

    [Fact]
    public async Task ClearCache_DeletesEveryName_SdFirst()
    {
        var link = new FakeLink { Lists = { [Sd] = new[] { "a.mp4", "b_90.mp4", "c.h264" }, [Internal] = new[] { "d.txt" } } };
        Assert.True(await Ops(link).ClearCacheAsync("d1"));
        Assert.Equal(new[] { "stop", "list:" + Sd, "delete:" + Sd + "a.mp4", "delete:" + Sd + "b_90.mp4", "delete:" + Sd + "c.h264",
            "list:" + Internal, "delete:" + Internal + "d.txt" }, link.Calls);
    }

    [Fact]
    public async Task ClearCache_OneDeleteFails_ReturnsFalse_DeletesTheRest()
    {
        var link = new FakeLink { FailDelete = "a.mp4", Lists = { [Sd] = new[] { "a.mp4", "b.mp4" }, [Internal] = new[] { "c.mp4" } } };
        Assert.False(await Ops(link).ClearCacheAsync("d1"));
        Assert.Equal(new[] { "stop", "list:" + Sd, "delete:" + Sd + "a.mp4", "delete:" + Sd + "b.mp4",
            "list:" + Internal, "delete:" + Internal + "c.mp4" }, link.Calls);
    }

    [Fact]
    public async Task ClearCache_SdListFails_ReturnsFalse_StillClearsInternal()
    {
        var link = new FakeLink { Lists = { [Sd] = null } };
        Assert.False(await Ops(link).ClearCacheAsync("d1"));
        Assert.Equal(new[] { "stop", "list:" + Sd, "list:" + Internal, "delete:" + Internal + "a.mp4" }, link.Calls);
    }

    [Theory]
    [InlineData("5inch", false)]
    [InlineData("88inch", true)]
    [InlineData(null, true)]
    [InlineData("unknown", true)]
    public async Task ClearCache_InternalSkippedOnlyOnNarrowPanel(string? panel, bool clearsInternal)
    {
        var link = new FakeLink { PanelName = panel };
        Assert.True(await Ops(link).ClearCacheAsync("d1"));
        var expected = new List<string> { "stop", "list:" + Sd, "delete:" + Sd + "a.mp4" };
        if (clearsInternal) expected.AddRange(new[] { "list:" + Internal, "delete:" + Internal + "a.mp4" });
        Assert.Equal(expected, link.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ClearCache_LinkThrows_ReturnsFalse(bool canceled, bool stopThrows)
    {
        var link = new FakeLink { Throw = canceled ? new OperationCanceledException() : new IOException("transport lost"), StopThrows = stopThrows };
        Assert.False(await Ops(link).ClearCacheAsync("d1"));
        Assert.Equal(stopThrows ? new[] { "stop" } : new[] { "stop", "list:" + Sd }, link.Calls);
    }

    // Guard with the manager's contract: null = an upload already runs, else the release action.
    private sealed class Guard
    {
        public bool Busy;
        public Action? Begin(string id)
        {
            if (Busy) return null;
            Busy = true;
            return () => Busy = false;
        }
    }

    private static string TempClip()
    {
        var path = Path.Combine(Path.GetTempPath(), "dfo-" + Guid.NewGuid().ToString("N") + ".mp4");
        File.WriteAllBytes(path, new byte[3]);
        return path;
    }

    [Fact]
    public async Task Upload_WhileOneIsPending_IsRefusedWithoutTouchingTheLink()
    {
        var link = new FakeLink { Pending = new TaskCompletionSource<DeviceFileOutcome>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var guard = new Guard();
        var ops = new DeviceFileOpsAdapter(_ => link, guard.Begin);
        var tmp = TempClip();

        var first = ops.UploadAsync("d1", @"internal\Video\", tmp);
        Assert.True(guard.Busy);
        Assert.False(await ops.UploadAsync("d1", @"internal\Video\", tmp));
        Assert.True(guard.Busy);
        link.Pending.SetResult(DeviceFileOutcome.Ok);

        Assert.True(await first);
        Assert.False(guard.Busy);
        Assert.Single(link.Calls);
        File.Delete(tmp);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("busy")]
    [InlineData("cancel")]
    [InlineData("throw")]
    [InlineData("missing")]
    public async Task Upload_AnyEnd_ReleasesTheGuard(string end)
    {
        var link = new FakeLink();
        if (end == "busy") link.UploadOutcome = DeviceFileOutcome.NoRoom;
        if (end == "cancel") link.Throw = new OperationCanceledException();
        if (end == "throw") link.Throw = new NotSupportedException();
        var guard = new Guard();
        var released = 0;
        var ops = new DeviceFileOpsAdapter(_ => link, id => guard.Begin(id) is { } done ? () => { released++; done(); } : null);
        var tmp = end == "missing" ? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp4") : TempClip();

        Assert.Equal(end == "ok", await ops.UploadAsync("d1", @"internal\Video\", tmp));

        Assert.Equal(1, released);
        Assert.False(guard.Busy);
        File.Delete(tmp);
    }

    // A link that overrides neither the fit query nor the purge upload.
    private sealed class PlainLink : IDeviceFileLink
    {
        private readonly FakeLink _inner = new();
        public List<string> Calls => _inner.Calls;
        public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct) => _inner.ReadStorageAsync(ct);
        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) => _inner.ListAsync(folder, ct);
        public Task<bool> DeleteAsync(string path, CancellationToken ct) => _inner.DeleteAsync(path, ct);
        public Task<long> SizeAsync(string path, CancellationToken ct) => _inner.SizeAsync(path, ct);
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) => _inner.UploadAsync(path, data, ct);
        public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct) => _inner.PlayVideoAsync(path, themeVideo, ct);
        public Task<bool> PlayImageAsync(string path, CancellationToken ct) => _inner.PlayImageAsync(path, ct);
        public Task<bool> StopAsync(CancellationToken ct) => _inner.StopAsync(ct);
    }

    private static IDeviceFileOps Ops(IDeviceFileLink link, Func<string, Action?>? guard = null) =>
        new DeviceFileOpsAdapter(id => id == "d1" ? link : null, guard);

    [Fact]
    public async Task Upload_PassesAllowPurgeToTheLink()
    {
        var link = new FakeLink();
        var ops = Ops(link);
        var tmp = TempClip();

        Assert.True(await ops.UploadAsync("d1", @"internal\Video\", tmp, true));
        Assert.True(await ops.UploadAsync("d1", @"internal\Video\", tmp, false));
        Assert.True(await ops.UploadAsync("d1", @"internal\Video\", tmp));

        Assert.Equal(new[] { true, false, false }, link.Purge);
        File.Delete(tmp);
    }

    [Theory]
    [InlineData(DeviceFit.Fits, 3)]
    [InlineData(DeviceFit.FitsAfterPurge, 3)]
    [InlineData(DeviceFit.NoRoom, 3)]
    [InlineData(null, 3)]
    [InlineData(DeviceFit.Fits, 0)]
    public async Task QueryFit_PassesResultPathAndLength(DeviceFit? fit, int size)
    {
        var link = new FakeLink { Fit = fit };
        var guard = new Guard();
        var tmp = TempClip();
        File.WriteAllBytes(tmp, new byte[size]);

        Assert.Equal(fit, await Ops(link, guard.Begin).QueryFitAsync("d1", @"internal\Video\", tmp));

        Assert.Equal(("/mnt/UDISK/video/" + Path.GetFileName(tmp), (long)size), Assert.Single(link.FitCalls));
        Assert.False(guard.Busy);
        File.Delete(tmp);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("root")]
    [InlineData("txt")]
    [InlineData("busy")]
    [InlineData("missing")]
    [InlineData("throw")]
    public async Task QueryFit_RefusedOrFailed_IsNull(string end)
    {
        var link = new FakeLink { Fit = DeviceFit.Fits };
        if (end == "throw") link.Throw = new NotSupportedException();
        var guard = new Guard { Busy = end == "busy" };
        var released = 0;
        var ops = Ops(link, id => guard.Begin(id) is { } done ? () => { released++; done(); } : null);
        var tmp = TempClip();
        var path = end == "txt" ? tmp + ".txt" : end == "missing" ? tmp + ".gone.mp4" : tmp;

        Assert.Null(await ops.QueryFitAsync(end == "id" ? "d2" : "d1", end == "root" ? "nope" : @"internal\Video\", path));

        Assert.Equal(end == "throw" ? 1 : 0, link.FitCalls.Count);
        Assert.Equal(end is "missing" or "throw" ? 1 : 0, released);
        File.Delete(tmp);
    }

    [Fact]
    public async Task LinkWithoutOverrides_FitIsNullAndPurgeUploadStillWorks()
    {
        var link = new PlainLink();
        var ops = Ops(link);
        var tmp = TempClip();

        Assert.Null(await ops.QueryFitAsync("d1", @"internal\Video\", tmp));
        Assert.True(await ops.UploadAsync("d1", @"internal\Video\", tmp, true));

        Assert.Equal("upload:/mnt/UDISK/video/" + Path.GetFileName(tmp) + ":3", Assert.Single(link.Calls));
        File.Delete(tmp);
    }
}
