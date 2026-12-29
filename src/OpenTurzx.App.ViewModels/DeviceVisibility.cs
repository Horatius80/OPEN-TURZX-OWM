// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App.ViewModels;

public enum DeviceVisibilityChoice { Auto, Shown, Hidden }

public sealed record SysInfoDeviceCandidate(string Id, string Name, bool IsActive, string LiveValue);

// Device ids stored in the global settings; display names never form an id.
public static class StableDeviceIds
{
    public static string Disk(string? volumeSerial, string model) =>
        string.IsNullOrEmpty(volumeSerial) ? "diskmodel:" + model : "disk:" + volumeSerial;

    // guid -> mac -> name (name only when the source gives neither).
    public static string Adapter(string? guid, string? mac, string name) =>
        !string.IsNullOrEmpty(guid) ? "net:" + guid : !string.IsNullOrEmpty(mac) ? "netmac:" + mac : "netname:" + name;

    public static string Fan(string sensorId) => "fan:" + sensorId;
}

// Tri-state choices as one global setting; lines "id\tchoice". Auto is not stored; unknown ids are kept.
public sealed class DeviceVisibilityStore
{
    private const string Key = "sysinfo.deviceVisibility";
    private readonly IAppSettingsStore _global;
    private readonly Dictionary<string, DeviceVisibilityChoice> _choices = new();

    public DeviceVisibilityStore(IAppSettingsStore global)
    {
        _global = global;
        foreach (var line in (global.Read(Key) ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Split('\t');
            if (p.Length == 2 && Enum.TryParse<DeviceVisibilityChoice>(p[1], out var c))
            {
                _choices[p[0]] = c;
            }
        }
    }

    public DeviceVisibilityChoice Get(string id) => _choices.TryGetValue(id, out var c) ? c : DeviceVisibilityChoice.Auto;

    public void Set(string id, DeviceVisibilityChoice choice)
    {
        if (choice == DeviceVisibilityChoice.Auto)
        {
            _choices.Remove(id);
        }
        else
        {
            _choices[id] = choice;
        }

        _global.Write(Key, string.Join("\n", _choices.Select(kv => kv.Key + "\t" + kv.Value)));
    }
}

// Auto = visible once seen active (sticky for this instance), Shown/Hidden override.
public sealed class DeviceVisibilityModel
{
    private readonly DeviceVisibilityStore _store;
    private readonly HashSet<string> _latched = new();
    private readonly Dictionary<string, bool> _visible = new();
    private readonly Dictionary<string, (int Hidden, int Total)> _cards = new();

    public DeviceVisibilityModel(DeviceVisibilityStore store) => _store = store;

    public void SetChoice(string id, DeviceVisibilityChoice choice) => _store.Set(id, choice);

    public DeviceVisibilityChoice GetChoice(string id) => _store.Get(id);

    public void ResetCard(string card, IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            _store.Set(id, DeviceVisibilityChoice.Auto);
        }
    }

    public void Evaluate(string card, IReadOnlyCollection<SysInfoDeviceCandidate> devices, bool fanSensorsPresent)
    {
        var hidden = 0;
        foreach (var d in devices)
        {
            if (d.IsActive)
            {
                _latched.Add(d.Id);
            }

            var choice = _store.Get(d.Id);
            var vis = choice == DeviceVisibilityChoice.Auto ? _latched.Contains(d.Id) : choice == DeviceVisibilityChoice.Shown;
            _visible[d.Id] = vis;
            hidden += vis ? 0 : 1;
        }

        _cards[card] = (hidden, devices.Count);
    }

    public bool IsVisible(string id) => !_visible.TryGetValue(id, out var v) || v;

    public int HiddenCount(string card) => _cards.TryGetValue(card, out var c) ? c.Hidden : 0;

    public bool IsAllHidden(string card) => _cards.TryGetValue(card, out var c) && c.Total > 0 && c.Hidden == c.Total;

    // Placeholders mean "driver missing", not "all fans read 0 RPM".
    public bool ShowFanPlaceholders(IReadOnlyCollection<SysInfoDeviceCandidate> fans, bool fanSensorsPresent) => !fanSensorsPresent;
}
