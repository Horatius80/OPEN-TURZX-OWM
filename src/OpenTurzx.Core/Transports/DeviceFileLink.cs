// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Transports;

// S01 5.1: op 100 values in KB; internal total/free already have the 512 reserved area subtracted.
public sealed record StorageInfo(long InternalTotal, long InternalUsed, long InternalFree, long SdTotal, long SdUsed, long SdFree);

public enum DeviceFileOutcome { Ok, StorageFailed, TooLarge, NoRoom, StopFailed, CreateFailed, NoCompletion, SizeMismatch, Failed }

// Room for a new file: now, only after the videos are deleted, or not at all.
public enum DeviceFit { Fits, FitsAfterPurge, NoRoom }

// Optional link seam: S01 5.2-5.5 device file ops (serial wide-gate panels). Null/false/Failed = not supported or failed.
public interface IDeviceFileLink
{
    string HandshakeText => string.Empty;
    Task<StorageInfo?> ReadStorageAsync(CancellationToken ct);
    Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct);
    Task<bool> DeleteAsync(string path, CancellationToken ct);
    Task<long> SizeAsync(string path, CancellationToken ct);
    Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct);
    // Videos are deleted to make room only with allowPurge.
    Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, bool allowPurge, CancellationToken ct) => UploadAsync(path, data, ct);
    // Null = unknown.
    Task<DeviceFit?> QueryFitAsync(string path, long length, CancellationToken ct) => Task.FromResult<DeviceFit?>(null);
    Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct);
    Task<bool> PlayImageAsync(string path, CancellationToken ct);
    Task<bool> StopAsync(CancellationToken ct);
}

// S01 5.9: serial video path lookup order and upload target.
public interface IDeviceVideoStartLink
{
    bool PrepareVideoStart(int imageFlip, int sleepDelay);
    bool FramesReady();
}

public static class DeviceVideoPaths
{
    private const string Sd = "/mnt/SDCARD/video/";

    private static string Internal(bool wide) => wide ? "/mnt/UDISK/video/" : "/root/video/";

    public static IReadOnlyList<string> Lookup(bool wide, string name, bool sdUsable)
    {
        var list = new List<string> { "/tmp/video/" + name, Internal(wide) + name };
        if (sdUsable) list.Add(Sd + name);
        return list;
    }

    public static string UploadTarget(bool wide, string name, bool sdUsable) => (sdUsable ? Sd : Internal(wide)) + name;
}
