// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Runtime.InteropServices;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 sec 3.1 P-AUDIO real seam. MMDeviceEnumerator -> GetDefaultAudioEndpoint(eRender, eMultimedia)
// -> Activate IAudioEndpointVolume -> GetMasterVolumeLevelScalar. Endpoint re-acquired on every read
// (cheap, follows default-device changes). Errors never throw: no device or failed call = null.
public sealed class CoreAudioMasterVolume : IMasterVolume, IDisposable
{
    private static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private readonly object _gate = new();
    private IMMDeviceEnumerator? _enumerator;
    private bool _disposed;

    public CoreAudioMasterVolume() { }

    public float? Scalar
    {
        get
        {
            lock (_gate)
            {
                if (_disposed) return null;
                object? dev = null, vol = null;
                try
                {
                    _enumerator ??= (IMMDeviceEnumerator?)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidEnumerator)!);
                    if (_enumerator is null) return null;
                    if (_enumerator.GetDefaultAudioEndpoint(0, 1, out var d) != 0 || d is null) return null;
                    dev = d;
                    var iid = IidEndpointVolume;
                    if (d.Activate(ref iid, 23, IntPtr.Zero, out vol) != 0 || vol is not IAudioEndpointVolume ep) return null;
                    if (ep.GetMasterVolumeLevelScalar(out var s) != 0) return null;
                    return float.IsNaN(s) ? null : Math.Clamp(s, 0f, 1f);
                }
                catch
                {
                    try { if (_enumerator is not null) Marshal.ReleaseComObject(_enumerator); } catch { }
                    _enumerator = null;
                    return null;
                }
                finally
                {
                    if (vol is not null) { try { Marshal.ReleaseComObject(vol); } catch { } }
                    if (dev is not null) { try { Marshal.ReleaseComObject(dev); } catch { } }
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_enumerator is not null) { try { Marshal.ReleaseComObject(_enumerator); } catch { } _enumerator = null; }
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out object devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    }
}
