// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.Shell;

// S20 sub-page file seam over the serial link's IDeviceFileLink (S01 5.2). Links without the seam (207, WCH, HID) fail/empty.
internal sealed class DeviceFileOpsAdapter : IDeviceFileOps
{
    private readonly Func<string, IDeviceFileLink?> _find;

    // Called before an upload: null = one already runs on that panel, else the action that releases it.
    private readonly Func<string, Action?>? _uploadGuard;

    public DeviceFileOpsAdapter(Func<string, IDeviceFileLink?> find, Func<string, Action?>? uploadGuard = null)
    {
        _find = find;
        _uploadGuard = uploadGuard;
    }

    // Sub-page root labels -> S01 5.1 device folders.
    internal static string? DevicePath(string root) => root switch
    {
        @"internal\Video\" => "/mnt/UDISK/video/",
        @"internal\Image\" => "/mnt/UDISK/img/",
        @"Karta SD\Video\" => "/mnt/SDCARD/video/",
        @"Karta SD\Obrazky\" => "/mnt/SDCARD/img/",
        _ => null,
    };

    public async Task<DeviceStorage?> ReadStorageAsync(string id)
    {
        try
        {
            if (_find(id) is not { } l || await l.ReadStorageAsync(CancellationToken.None) is not { } s) return null;
            return new DeviceStorage(s.InternalTotal * 1024, s.InternalUsed * 1024, s.SdTotal * 1024, s.SdUsed * 1024, l.HandshakeText, s.InternalFree * 1024, s.SdFree * 1024);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string id, string root)
    {
        try
        {
            return _find(id) is { } l && DevicePath(root) is { } p ? await l.ListAsync(p, CancellationToken.None) ?? Array.Empty<string>() : Array.Empty<string>();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    // A-071: any other file type is refused before the device is touched.
    private static bool IsUploadable(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".mp4" or ".gif" or ".h264";

    public async Task<DeviceFit?> QueryFitAsync(string id, string root, string localPath)
    {
        Action? release = null;
        try
        {
            if (!IsUploadable(localPath) || _find(id) is not { } l || DevicePath(root) is not { } p) return null;
            if (_uploadGuard is not null && (release = _uploadGuard(id)) is null) return null;
            return await l.QueryFitAsync(p + Path.GetFileName(localPath), new FileInfo(localPath).Length, CancellationToken.None);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            release?.Invoke();
        }
    }

    public Task<bool> UploadAsync(string id, string root, string localPath) => UploadAsync(id, root, localPath, false);

    public async Task<bool> UploadAsync(string id, string root, string localPath, bool allowPurge)
    {
        Action? release = null;
        try
        {
            if (!IsUploadable(localPath) || _find(id) is not { } l || DevicePath(root) is not { } p) return false;
            if (_uploadGuard is not null && (release = _uploadGuard(id)) is null) return false;
            return await l.UploadAsync(p + Path.GetFileName(localPath), await File.ReadAllBytesAsync(localPath), allowPurge, CancellationToken.None) == DeviceFileOutcome.Ok;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            release?.Invoke();
        }
    }

    public async Task<bool> DeleteAsync(string id, string root, string name)
    {
        try
        {
            return _find(id) is { } l && DevicePath(root) is { } p && await l.DeleteAsync(p + name, CancellationToken.None);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<bool> PlayAsync(string id, string root, string name)
    {
        try
        {
            if (_find(id) is not { } l || DevicePath(root) is not { } p) return false;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is not (".mp4" or ".h264")) return await l.PlayImageAsync(p + name, CancellationToken.None);
            await l.StopAsync(CancellationToken.None);
            return await l.PlayVideoAsync(p + name, false, CancellationToken.None);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Removes every video on the device, SD first; a narrow panel has no internal video store.
    public async Task<bool> ClearCacheAsync(string id)
    {
        try
        {
            if (_find(id) is not { } l || !await l.StopAsync(CancellationToken.None)) return false;
            var narrow = l is IDeviceIdentity { PanelName: { } n } && SerialPanelTable.ByName(n) is { WideGate: false };
            var ok = true;
            foreach (var root in narrow ? new[] { @"Karta SD\Video\" } : new[] { @"Karta SD\Video\", @"internal\Video\" })
            {
                var folder = DevicePath(root)!;
                if (await l.ListAsync(folder, CancellationToken.None) is not { } names)
                {
                    ok = false;
                    continue;
                }
                foreach (var name in names) ok &= await l.DeleteAsync(folder + name, CancellationToken.None);
            }
            return ok;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsSupported(string id) => _find(id) is not null;

    public async Task StopAsync(string id)
    {
        try
        {
            if (_find(id) is { } l) await l.StopAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            return;
        }
    }
}
