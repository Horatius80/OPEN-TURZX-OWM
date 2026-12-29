// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Telemetry.Providers;

// S06 sec 2.2, 2.4, 2.5, 3.2 OS-data seams. Real WMI/PDH/DriveInfo/NetworkInterface adapters come later (Nexus).
// Tests inject fakes. Units: MB, bytes (cumulative), percent 0..100, degC.
// SIGNATURE-ONLY (CEO authorization): no bodies.

public interface IRamInfo
{
    long TotalMb { get; }
    long AvailableMb { get; }
    // installed physical RAM (firmware/SMBIOS); 0 = unknown
    long InstalledMb => 0;
}

public interface IDriveInfo
{
    // Single letter without colon, any case.
    string Letter { get; }
    bool IsReady { get; }
    double TotalBytes { get; }
    double FreeBytes { get; }
}

public interface IDriveSource
{
    IReadOnlyList<IDriveInfo> GetDrives();
}

public interface IGpuAdapter
{
    string HardwareId { get; }
    long DedicatedTotalMb { get; }
    long DedicatedUsedMb { get; }
    // DXGI description (gpu.model source). Empty when unknown.
    string Description => string.Empty;
    // PDH engine utilisation per adapter LUID, 0..100. Null when no PDH sample.
    double? LoadPercent => null;
    // Built-in (shared-memory) GPU. Automatic selection prefers a non-integrated adapter.
    bool IsIntegrated => false;
}

public interface IGpuAdapters
{
    // Settings order (S08); sub index = position in this list.
    IReadOnlyList<IGpuAdapter> Adapters { get; }
}

public interface INetInterface
{
    string Name { get; }
    bool IsUp { get; }
    bool IsLoopback { get; }
    bool IsTunnel { get; }
    long BytesSent { get; }
    long BytesReceived { get; }
}

public interface INetInterfaces
{
    IReadOnlyList<INetInterface> Interfaces { get; }
}

public interface ICpuCores
{
    // Logical processors; index = core:N (0-based). Percent 0..100.
    IReadOnlyList<double> LoadPercent { get; }
    // False until the source has its second sample (S06 4 startup). Default true: no warm-up.
    bool IsReady => true;
}

// Optional readiness of a whole list source; lists without it are always ready.
public interface IReadyGate
{
    bool IsReady { get; }
}

public interface IPhysicalDisk
{
    string HardwareId { get; }
    double? TemperatureC { get; }
    double? ActivityPercent { get; }
    // False until the source has its second sample (S06 4 startup). Default true: no warm-up.
    bool IsReady => true;
}

// Local wall-clock "now" (S06 2.5). Not the engine's monotonic ITimeSource.
public interface ILocalClock
{
    DateTime Now { get; }
}

// S25 disk.info seam: internal fixed volumes only (letter without colon), static data.
public interface IDiskVolume
{
    string Letter { get; }
    string? Model { get; }
    OpenTurzx.Core.Telemetry.Providers.Windows.DiskBusType Bus { get; }
    long TotalBytes { get; }
    int? DiskNumber { get; }
    // Volume serial number as 8 uppercase hex digits; null when unknown.
    string? VolumeSerial { get; }
}

public interface IDiskVolumes
{
    IReadOnlyList<IDiskVolume> Volumes { get; }
}

// S25 net.adapters seam: static adapter list.
public interface INetAdapter
{
    string Name { get; }
    string? Description { get; }
    bool IsUp { get; }
    bool IsLoopback { get; }
    bool IsTunnel { get; }
    bool IsVirtual { get; }
    long SpeedBps { get; }
    // NetworkInterface.Id ("{GUID}"); null when unknown.
    string? Id { get; }
    // Physical address, 12 uppercase hex; null when unknown.
    string? Mac { get; }
}

public interface INetAdapters
{
    IReadOnlyList<INetAdapter> Adapters { get; }
}
