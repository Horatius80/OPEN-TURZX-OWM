// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.Core.Transports;

// S01 sec 0 (items 3, 4, 8), S02 sec 3.5, S08 2.3 / 2.5 / 5.5, S09 3.1. RED: throwing stubs.
// Mapping to IDeviceLink (no Connect/Disconnect/Dispose members on the seam):
//   Connect = IDeviceLink.Open() (bool), Disconnect = Close(), exit behaviour = PowerOff().
//   IDeviceLink is not IDisposable, so "Dispose" has no seam yet (gap, see report).

public enum DeviceRuntimeState { Connecting, Connected, Reconnecting, Busy, Disconnected, Off }

// Name fallback (S01 0.9): "{Transport} {VID:X4}:{PID:X4}" until a panel identity query exists.
public sealed record DeviceRuntimeEntry(string Id, string Name, DeviceRuntimeState State, string? Code = null, string? PanelName = null);

// Polling seam: Every(period, tick) returns a handle; Dispose cancels the schedule.
public interface IDeviceScheduler
{
    IDisposable Every(TimeSpan period, Action tick);

    // Runs the first scan. Default: inline on the caller (deterministic for manual/test schedulers).
    // Real-time schedulers override this to run off the caller thread so a blocking Open cannot stall startup.
    Task RunFirst(Action work)
    {
        work();
        return Task.CompletedTask;
    }
}

public sealed record DeviceRuntimeOptions
{
    public TimeSpan RescanInterval { get; init; } = TimeSpan.FromSeconds(2);

    // S02 sec 4 / S08 4.3 devices[].sleepMode per device id (stub seam; default false).
    public Func<string, bool> SleepModeLookup { get; init; } = _ => false;

    // T1000: configured brightness per device id, preset before every Open (null = leave the link default).
    public Func<string, int?> BrightnessLookup { get; init; } = _ => null;

    // S21g shell.compatStart read live; true skips PowerOff on exit.
    public Func<bool> CompatStartLookup { get; init; } = () => false;

    // S01 A7 seams: companion presence, clock, and optional one-shot wake when display is absent.
    public Func<bool> CompanionPresent { get; init; } = () => false;
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;
    public Action? WakeCompanion { get; init; }
    public TimeSpan CompanionWakeDelay { get; init; } = TimeSpan.FromSeconds(5);

    // S08 6.3 file log seam.
    public OpenTurzx.Core.Logging.RollingLog? Log { get; init; }

    // S16 UR10 (a): pre-open check for another program holding the panel (default: never owned).
    public IForeignOwnerProbe ForeignOwnerProbe { get; init; } = NeverOwnedForeignOwnerProbe.Instance;

    // T052: (legacyId, newId) -> migrated; called once per new device before it is opened.
    public Func<string, string, bool>? MigrateDeviceId { get; init; }
    public Func<string, string?>? NameLookup { get; init; }
}

// Optional identity of an opened link (for logs only).
public interface IDeviceIdentity
{
    string? PanelName { get; }
    string? RomVersion { get; }
}

// Optional seam: WCH op 0x38 StopVideo (sent by the runtime on connect and on release).
public interface IVideoStopLink
{
    bool StopVideo();
}

public sealed class DeviceRuntime : IDeviceRuntime
{
    public DeviceRuntime(
        Func<IReadOnlyList<DeviceCandidate>> scan,
        Func<DeviceCandidate, IDeviceLink> linkFactory,
        IDeviceScheduler scheduler,
        DeviceRuntimeOptions? options = null)
    {
        _scan = scan;
        _linkFactory = linkFactory;
        _scheduler = scheduler;
        _options = options ?? new DeviceRuntimeOptions();
    }

    private readonly Func<IReadOnlyList<DeviceCandidate>> _scan;
    private readonly Func<DeviceCandidate, IDeviceLink> _linkFactory;
    private readonly IDeviceScheduler _scheduler;
    private readonly DeviceRuntimeOptions _options;

    private sealed class Slot
    {
        public Slot(string id, string baseId, string address, string name, IDeviceLink link, string? code = null)
        {
            Id = id; BaseId = baseId; Address = address; Name = name; Link = link; Code = code;
        }
        public string Id { get; }
        public string BaseId { get; }
        public string Address { get; }
        public string Name { get; }
        public IDeviceLink Link { get; }
        public string? Code { get; }
        public DeviceRuntimeState State { get; set; } = DeviceRuntimeState.Connecting;
        public bool Opening { get; set; }
        public bool Removed { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Slot> _slots = new();
    private readonly Dictionary<string, List<PendingEntry>> _pending = new();
    // T1215: ids whose port a release still closes (discovery leaves them alone), and the end of all releases so far.
    private readonly HashSet<string> _releasingIds = new();
    private Task _released = Task.CompletedTask;
    // T1219: slots out of service whose port the scan thread still has to close.
    private readonly Dictionary<Slot, TaskCompletionSource> _closing = new();

    private sealed record PendingEntry(Action<IDeviceLink> Send, string? Kind);
    private IDisposable? _schedule;
    private IDisposable? _busySchedule;

    public event Action? DevicesChanged;

    // T1215: called outside _gate before a link is closed; returns when no other thread uses the link any more.
    public Action<IDeviceLink>? BeforeLinkClose { get; set; }

    // S01 A7: true after 60 s of continuous companion-only presence (CA88 seen, no display candidate).
    public bool CompanionOnly
    {
        get
        {
            lock (_gate)
                return _companionSince is { } t && _options.Clock() - t >= CompanionOnlyDelay;
        }
    }

    private static readonly TimeSpan CompanionOnlyDelay = TimeSpan.FromSeconds(60);
    private DateTimeOffset? _companionSince;
    private bool _companionLogged;
    private bool _companionWakeSent;
    private bool _companionPublished;

    private void UpdateCompanion(IReadOnlyList<DeviceCandidate> found, ref bool changed)
    {
        bool present = found.Count == 0 && (found is ScanResult { CompanionPresent: true } || _options.CompanionPresent());
        Action? wakeToRun = null;
        lock (_gate)
        {
            if (!present) { _companionSince = null; _companionLogged = false; _companionWakeSent = false; }
            else
            {
                _companionSince ??= _options.Clock();
                if (!_companionWakeSent && _options.WakeCompanion is { } wake && _options.Clock() - _companionSince.Value >= _options.CompanionWakeDelay)
                {
                    _companionWakeSent = true;
                    wakeToRun = wake;
                }
            }
        }
        if (wakeToRun is not null)
        {
            try { wakeToRun(); }
            catch (Exception ex) { Log(OpenTurzx.Core.Logging.LogLevel.Warn, "companion wake failed: " + ex.Message); }
        }
        bool isOnly = CompanionOnly;
        if (isOnly && !_companionLogged)
        {
            _companionLogged = true;
            Log(OpenTurzx.Core.Logging.LogLevel.Info, "companion only: display missing");
        }
        if (isOnly != _companionPublished)
        {
            _companionPublished = isOnly;
            changed = true;
        }
    }

    // Current device list keyed by stable id (S08 5.5).
    public IReadOnlyList<DeviceRuntimeEntry> Devices
    {
        get
        {
            lock (_gate)
            {
                var list = new List<DeviceRuntimeEntry>(_slots.Count);
                foreach (Slot s in _slots.Values) list.Add(new DeviceRuntimeEntry(s.Id, s.Name, s.State, s.Code, OpenTurzx.Core.Frames.LinkSeams.Find<IDeviceIdentity>(s.Link)?.PanelName));
                return list;
            }
        }
    }

    // Stable id (S01 0.9): transport + real serial; else transport + VID:PID + port address (a serial with '&' is a Windows instance id, port-bound).
    internal static string StableId(DeviceCandidate c) =>
        HasSerial(c.Serial)
            ? $"{c.Transport}:{c.Serial}"
            : $"{c.Transport}:{c.Vid:X4}:{c.Pid:X4}@{(c.Address ?? "").Trim().ToUpperInvariant()}";

    // Pre-T052 id formula; source key of the lazy devices.json migration.
    internal static string LegacyStableId(DeviceCandidate c) =>
        $"{c.Transport}:{(string.IsNullOrEmpty(c.Serial) ? c.Address : c.Serial)}";

    private static bool HasSerial(string? s) => !string.IsNullOrWhiteSpace(s) && s.IndexOf('&') < 0;

    // T1225: unique id for a colliding panel; appends #N suffix to the base id.
    internal static string CollidedId(string baseId, int collisionIndex) => $"{baseId}#{collisionIndex}";

    // Completes once the first scan has run, even when it failed; stays incomplete until discovery starts.
    public Task FirstScan => _firstScan.Task;
    private readonly TaskCompletionSource _firstScan = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void StartDiscovery()
    {
        lock (_gate)
        {
            _schedule?.Dispose();
            _busySchedule?.Dispose();
            _schedule = _scheduler.Every(_options.RescanInterval, Tick);
            _busySchedule = _scheduler.Every(BusyRecheck, BusyTick);
        }
        // First scan goes through the injected scheduler: inline for manual schedulers (deterministic),
        // off-thread for real ones (bounded wait so quick scans are visible on return).
        Task first = _scheduler.RunFirst(Tick);
        try { first.Wait(FirstScanWaitMs); } catch (AggregateException) { }
    }

    private const int FirstScanWaitMs = 100;
    private readonly object _tickGate = new();
    private int _lastScanCount = -1;

    private void Log(OpenTurzx.Core.Logging.LogLevel level, string msg)
    {
        try { _options.Log?.Write(level, "device", msg); } catch { }
    }

    private static string RedId(string id)
    {
        int i = id.IndexOf(':');
        return i < 0 ? OpenTurzx.Core.Logging.Redactor.Serial(id) : id.Substring(0, i + 1) + OpenTurzx.Core.Logging.Redactor.Serial(id.Substring(i + 1));
    }

    public void StopPipeline()
    {
        lock (_gate)
        {
            _schedule?.Dispose();
            _schedule = null;
            _busySchedule?.Dispose();
            _busySchedule = null;
        }
    }

    // S02 3.5 / S08 5.5 seam (S02 3.5): live link for a connected stable id; false when not connected.
    public bool TryGetLink(string id, out IDeviceLink link)
    {
        lock (_gate)
        {
            if (_slots.TryGetValue(id, out Slot? s) && !s.Removed && s.State == DeviceRuntimeState.Connected)
            {
                link = s.Link;
                return true;
            }
        }
        link = null!;
        return false;
    }

    // PM A-043/A-044: runs now on a connected link, else once when the slot connects (before any frame send).
    // T866: a non-null kind replaces any older pending entry of the same kind for this id; the new entry is appended at the end.
    public void EnqueueCommand(string id, Action<IDeviceLink> send, string? kind = null)
    {
        IDeviceLink link;
        lock (_gate)
        {
            if (!_slots.TryGetValue(id, out Slot? s) || s.Removed || s.State != DeviceRuntimeState.Connected)
            {
                if (!_pending.TryGetValue(id, out List<PendingEntry>? queue)) _pending[id] = queue = new();
                if (kind is not null) queue.RemoveAll(e => e.Kind == kind);
                queue.Add(new PendingEntry(send, kind));
                return;
            }
            link = s.Link;
        }
        RunCommand(id, link, send);
    }

    public void EnqueueBrightness(string id, int percent) => EnqueueCommand(id, link => link.SetBrightness(percent), "brightness");

    public void EnqueueRotation(string id, int degrees) => EnqueueCommand(id, link => link.SetRotation(degrees), "rotation");

    private void RunCommand(string id, IDeviceLink link, Action<IDeviceLink> send)
    {
        try { send(link); }
        catch (Exception ex)
        {
            Log(OpenTurzx.Core.Logging.LogLevel.Warn, $"command failed for {RedId(id)}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void Tick()
    {
        if (!Monitor.TryEnter(_tickGate)) return;
        try { TickCore(); }
        catch (Exception ex) { Log(OpenTurzx.Core.Logging.LogLevel.Error, "tick failed: " + ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            _firstScan.TrySetResult();
            Monitor.Exit(_tickGate);
        }
    }

    private static string AddressOf(DeviceCandidate c) => (c.Address ?? "").Trim().ToUpperInvariant();

    // T1225: devices with one base id on different ports get #N ids. A connected device keeps its id,
    // whatever the scan order; the others take the first free one. Called under _gate.
    private List<(DeviceCandidate Candidate, string Id)> AssignIds(IReadOnlyList<DeviceCandidate> found)
    {
        var entries = new List<(DeviceCandidate Candidate, string BaseId, string Address)>();
        var known = new HashSet<(string, string)>();
        foreach (DeviceCandidate c in found)
        {
            string baseId = StableId(c), address = AddressOf(c);
            if (known.Add((baseId, address))) entries.Add((c, baseId, address));
        }
        var ids = new string?[entries.Count];
        var taken = new HashSet<string>();
        for (int i = 0; i < entries.Count; i++)
            foreach (Slot s in _slots.Values)
                if (s.BaseId == entries[i].BaseId && s.Address == entries[i].Address && taken.Add(s.Id))
                {
                    ids[i] = s.Id;
                    break;
                }
        var result = new List<(DeviceCandidate, string)>();
        for (int i = 0; i < entries.Count; i++)
        {
            string id = ids[i] ?? entries[i].BaseId;
            if (ids[i] is null)
                for (int n = 1; !taken.Add(id); n++) id = CollidedId(entries[i].BaseId, n);
            result.Add((entries[i].Candidate, id));
        }
        return result;
    }

    private void TickCore()
    {
        IReadOnlyList<DeviceCandidate> found;
        try { found = _scan(); }
        catch (Exception ex)
        {
            Log(OpenTurzx.Core.Logging.LogLevel.Warn, "scan failed: " + ex.GetType().Name + ": " + ex.Message);
            return;
        }
        if (found.Count != _lastScanCount)
        {
            _lastScanCount = found.Count;
            Log(OpenTurzx.Core.Logging.LogLevel.Info, $"scan: {found.Count} candidates");
        }
        var toClose = new List<Slot>();
        var toOpen = new List<Slot>();
        var migrations = new List<(string Legacy, string New)>();
        bool changed = false;
        UpdateCompanion(found, ref changed);
        lock (_gate)
        {
            if (_schedule is null) return;
            var seen = new HashSet<string>();
            foreach ((DeviceCandidate c, string id) in AssignIds(found))
            {
                if (!seen.Add(id) || _releasingIds.Contains(id)) continue;
                // Same device on another port: it keeps its id, the link to the old port closes and a new one opens.
                if (_slots.TryGetValue(id, out Slot? held) && held.Address != AddressOf(c)) Retire(held);
                if (!_slots.TryGetValue(id, out Slot? slot))
                {
                    var savedName = _options.NameLookup?.Invoke(id);
                    slot = new Slot(id, StableId(c), AddressOf(c), string.IsNullOrWhiteSpace(savedName) ? $"{c.Transport} {c.Vid:X4}:{c.Pid:X4}" : savedName, _linkFactory(c), $"VID_{c.Vid:X4}&PID_{c.Pid:X4}");
                    _slots[id] = slot;
                    Log(OpenTurzx.Core.Logging.LogLevel.Info, $"found {RedId(id)} {c.Transport}");
                    string legacy = LegacyStableId(c);
                    if (_options.MigrateDeviceId is not null && legacy != id) migrations.Add((legacy, id));
                    changed = true;
                }
                if (!slot.Opening && slot.State is DeviceRuntimeState.Connecting or DeviceRuntimeState.Reconnecting)
                {
                    slot.Opening = true;
                    toOpen.Add(slot);
                }
            }
            foreach (string id in new List<string>(_slots.Keys))
            {
                if (!seen.Contains(id)) Retire(_slots[id]);
            }
        }
        foreach (Slot s in toClose) CloseRemoved(s);
        foreach ((string legacy, string id) in migrations) MigrateId(legacy, id);
        OpenSlots(toOpen, ref changed, toOpen.Count > 0 && ProbeOwned());
        if (changed) DevicesChanged?.Invoke();

        // Called under _gate.
        void Retire(Slot gone)
        {
            _slots.Remove(gone.Id);
            _pending.Remove(gone.Id);
            gone.Removed = true;
            Log(OpenTurzx.Core.Logging.LogLevel.Info, $"lost {RedId(gone.Id)}");
            _closing[gone] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!gone.Opening) toClose.Add(gone);
            changed = true;
        }
    }

    // Hook runs outside _gate; a failing migration never blocks the connection.
    private void MigrateId(string legacy, string id)
    {
        try
        {
            if (!_options.MigrateDeviceId!(legacy, id))
                Log(OpenTurzx.Core.Logging.LogLevel.Info, $"id migration skipped for {RedId(id)}: no legacy row or new key exists");
        }
        catch (Exception ex)
        {
            Log(OpenTurzx.Core.Logging.LogLevel.Warn, $"id migration failed for {RedId(id)}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private bool ProbeOwned()
    {
        try { return _options.ForeignOwnerProbe.IsPanelOwnedByOther(); }
        catch (Exception ex)
        {
            Log(OpenTurzx.Core.Logging.LogLevel.Warn, "foreign-owner probe failed: " + ex.GetType().Name);
            return false;
        }
    }

    // S16 UR10: a port held by another app (access denied) maps to Busy; Busy slots are rechecked on their own slower timer.
    private static readonly TimeSpan BusyRecheck = TimeSpan.FromSeconds(10);

    private void BusyTick()
    {
        if (!Monitor.TryEnter(_tickGate)) return;
        try
        {
            var toOpen = new List<Slot>();
            var toYield = new List<Slot>();
            lock (_gate)
            {
                if (_schedule is null) return;
            }
            bool owned = ProbeOwned();
            lock (_gate)
            {
                if (_schedule is null) return;
                foreach (Slot s in _slots.Values)
                {
                    if (s.Opening || s.Removed) continue;
                    if (s.State == DeviceRuntimeState.Busy)
                    {
                        s.Opening = true;
                        toOpen.Add(s);
                    }
                    else if (owned && s.State == DeviceRuntimeState.Connected)
                    {
                        s.State = DeviceRuntimeState.Busy;
                        toYield.Add(s);
                    }
                }
            }
            bool changed = toYield.Count > 0;
            // Another app took the panel: release our handle only, never send exit commands into its session.
            foreach (Slot s in toYield)
            {
                Log(OpenTurzx.Core.Logging.LogLevel.Info, $"foreign owner detected, releasing {RedId(s.Id)}");
                InvokeBeforeLinkClose(s.Link);
                try { s.Link.Close(); } catch { }
            }
            OpenSlots(toOpen, ref changed, owned);
            if (changed) DevicesChanged?.Invoke();
        }
        catch (Exception ex) { Log(OpenTurzx.Core.Logging.LogLevel.Error, "busy recheck failed: " + ex.GetType().Name + ": " + ex.Message); }
        finally { Monitor.Exit(_tickGate); }
    }

    private void OpenSlots(List<Slot> slots, ref bool changed, bool owned = false)
    {
        foreach (Slot s in slots)
        {
            if (owned)
            {
                bool removed;
                lock (_gate)
                {
                    s.Opening = false;
                    removed = s.Removed;
                    if (!removed) s.State = DeviceRuntimeState.Busy;
                }
                if (removed) CloseRemoved(s);
                changed = true;
                continue;
            }
            bool ok;
            bool busy = false;
            string serial = OpenTurzx.Core.Logging.Redactor.Serial(s.Id.Substring(s.Id.IndexOf(':') + 1));
            if (LinkSeams.Find<IInitialBrightnessLink>(s.Link) is { } initial)
            {
                try { if (_options.BrightnessLookup(s.Id) is int percent) initial.PresetBrightness(percent); }
                catch (Exception ex) { Log(OpenTurzx.Core.Logging.LogLevel.Warn, $"brightness preset failed for {RedId(s.Id)}: {ex.GetType().Name}"); }
            }
            try { ok = s.Link.Open(); }
            catch (Exception ex)
            {
                ok = false;
                busy = ex is UnauthorizedAccessException;
                Log(OpenTurzx.Core.Logging.LogLevel.Warn, $"open failed {s.Name} {serial}: {ex.GetType().Name}: {ex.Message}");
            }
            if (ok) SendStopVideo(s.Link, s.Id);
            bool closeNow;
            while (true)
            {
                Action<IDeviceLink> send;
                lock (_gate)
                {
                    closeNow = s.Removed;
                    // Connected is published only once the queue is empty, so no frame overtakes a pending command.
                    if (closeNow || !ok || !_pending.TryGetValue(s.Id, out List<PendingEntry>? queue) || queue.Count == 0)
                    {
                        s.Opening = false;
                        if (!closeNow) s.State = ok ? DeviceRuntimeState.Connected : busy ? DeviceRuntimeState.Busy : DeviceRuntimeState.Reconnecting;
                        break;
                    }
                    send = queue[0].Send;
                    queue.RemoveAt(0);
                }
                RunCommand(s.Id, s.Link, send);
            }
            if (ok && !closeNow)
            {
                var ident = s.Link as IDeviceIdentity;
                Log(OpenTurzx.Core.Logging.LogLevel.Info, $"open ok {RedId(s.Id)} panel={ident?.PanelName ?? "unknown"} rom={ident?.RomVersion ?? "unknown"}");
            }
            if (closeNow) CloseRemoved(s);
            changed = true;
        }
    }

    // Sends the video stop now; unknown or disconnected ids are a no-op (nothing queued).
    public void StopDeviceVideo(string id)
    {
        if (TryGetLink(id, out IDeviceLink link)) SendStopVideo(link, id);
    }

    private void SendStopVideo(IDeviceLink link, string id)
    {
        if (link.Kind != DeviceTransportKind.Wch) return;
        var v = LinkSeams.Find<IVideoStopLink>(link);
        if (v is null) return;
        try
        {
            if (!v.StopVideo()) Log(OpenTurzx.Core.Logging.LogLevel.Warn, "stop video failed " + RedId(id));
        }
        catch (Exception ex)
        {
            Log(OpenTurzx.Core.Logging.LogLevel.Warn, "stop video threw " + ex.GetType().Name);
        }
    }

    // A failing hook is logged and never keeps the link open.
    private void InvokeBeforeLinkClose(IDeviceLink link)
    {
        try { BeforeLinkClose?.Invoke(link); }
        catch (Exception ex)
        {
            Log(OpenTurzx.Core.Logging.LogLevel.Warn, "before-close hook failed: " + ex.GetType().Name);
        }
    }

    private static void CloseLink(IDeviceLink link)
    {
        try { link.Close(); } catch { }
        try { (link as IDisposable)?.Dispose(); } catch { }
    }

    // Closes a removed or released slot on the scan thread and lets a waiting release continue.
    private void CloseRemoved(Slot s)
    {
        InvokeBeforeLinkClose(s.Link);
        CloseLink(s.Link);
        lock (_gate)
        {
            _releasingIds.Remove(s.Id);
            if (_closing.Remove(s, out TaskCompletionSource? done)) done.SetResult();
        }
    }

    public async Task ReleaseAsync(bool forceOff, CancellationToken ct)
    {
        StopPipeline();
        Task released;
        lock (_gate)
        {
            // A release that still runs is awaited too: the caller may hand the ports over when this returns.
            var tasks = new List<Task>();
            if (!_released.IsCompleted) tasks.Add(_released);
            foreach (Slot s in _slots.Values)
            {
                bool wasConnected = s.State == DeviceRuntimeState.Connected;
                s.Removed = true;
                s.State = DeviceRuntimeState.Disconnected;
                _releasingIds.Add(s.Id);
                // An opening link belongs to the scan thread, which closes it when Open returns.
                if (s.Opening) _closing[s] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                else tasks.Add(Task.Run(() => ReleaseSlot(s, wasConnected)));
            }
            _slots.Clear();
            foreach (TaskCompletionSource pending in _closing.Values) tasks.Add(pending.Task);
            released = _released = Task.WhenAll(tasks);
        }
        DevicesChanged?.Invoke();
        await released.WaitAsync(ct).ConfigureAwait(false);

        void ReleaseSlot(Slot s, bool wasConnected)
        {
            try
            {
                InvokeBeforeLinkClose(s.Link);
                if (wasConnected)
                {
                    SendStopVideo(s.Link, s.Id);
                    // S02 4.2 P1: plain exit sends nothing; only exit-and-turn-off powers off (display link only).
                    if (forceOff)
                    {
                        var exitLink = s.Link as IExitSequenceLink;
                        if (exitLink != null) { try { exitLink.SaveConfigForExit(); } catch { } }
                        if (s.Link.Kind == DeviceTransportKind.Wch || s.Link.Kind == DeviceTransportKind.Dev207)
                        {
                            try { s.Link.SetBrightness(0); } catch { }
                        }
                        bool sleep = false;
                        try { sleep = _options.SleepModeLookup(s.Id) || _options.CompatStartLookup(); } catch { }
                        if (!sleep)
                        {
                            try { s.Link.PowerOff(); } catch { }
                        }
                        if (exitLink != null) { try { exitLink.ShutScreen(); } catch { } }
                    }
                }
                CloseLink(s.Link);
            }
            finally { lock (_gate) _releasingIds.Remove(s.Id); }
        }
    }
}
