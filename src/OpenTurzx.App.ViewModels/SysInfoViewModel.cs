// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using static OpenTurzx.App.ViewModels.InfoFormat;

namespace OpenTurzx.App.ViewModels;

public sealed record SysInfoRow(string? LabelKey, string Number, string Unit = "", double? Fraction = null, string? Text = null)
{
    // Joined form for callers that show one text; plain space before the degree units, NBSP otherwise.
    public string Value => Unit.Length == 0 ? Number : Number + (Unit[0] == '°' ? " " : " ") + Unit;
}

// Devices = ids of the shown devices with their row count (in row order); null for cards without a picker.
public sealed record SysInfoGroup(string TitleKey, int Column, IReadOnlyList<SysInfoRow> Rows, int HiddenCount = 0, IReadOnlyList<(string Id, int RowCount)>? Devices = null);

// S25 SysInfo page: static hardware facts plus a few live values. Rows with missing data are hidden,
// groups without rows are hidden. Updated on the 1 Hz tick; empty until the first tick.
public sealed class SysInfoViewModel : INotifyPropertyChanged
{
    private const string Nbsp = " ";
    private const string Dot = " · ";

    public static readonly IReadOnlyCollection<string> DemandedKeys = new[]
    {
        "cpu.model.full", "cpu.load", "cpu.max.load", "cpu.clock", "cpu.temp", "cpu.ccd1.temp", "cpu.ccd2.temp", "cpu.power", "cpu.voltage",
        "gpu.model.full", "gpu.load", "gpu.video.load", "gpu.clock", "gpu.mem.clock", "gpu.temp", "gpu.hotspot", "gpu.mem.temp", "gpu.power", "gpu.fan.pct", "gpu.mem.used", "gpu.mem.free",
        "mb.vrm.temp", "mb.chipset.temp",
        "ram.total.gb", "ram.used.gb", "ram.free.gb", "ram.modules", "ram.parts",
        "disk.info", "disk.volume.used", "disk.temp", "disk.health",
        "net.adapters", "net.down", "net.up",
        "cpu.fan", "gpu.fan", "fan.cpuopt", "fan.pump",
        "fan.case1", "fan.case2", "fan.case3", "fan.case4", "fan.case5", "fan.case6", "fan.case7", "fan.case8",
    };

    private readonly IInfoTelemetrySource _source;
    private readonly Func<string, string> _text;
    private readonly Dictionary<string, double> _peaks = new();
    private readonly DeviceVisibilityModel? _visibility;
    private string _signature = string.Empty;
    private readonly Dictionary<string, List<SysInfoDeviceCandidate>> _candidates = new();
    private readonly Dictionary<string, List<(string Id, int RowCount)>> _shown = new();

    public SysInfoViewModel(IInfoTelemetrySource source, IUiTick tick, Func<string, string> text, DeviceVisibilityModel? visibility = null)
    {
        _visibility = visibility;
        _source = source;
        _text = text;
        tick.Tick += (_, _) => Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<SysInfoGroup> Groups { get; private set; } = Array.Empty<SysInfoGroup>();

    // S25d picker data: the visibility model, all devices of a card (shown or not) and the "no fan driver" flag.
    public DeviceVisibilityModel? Visibility => _visibility;

    public bool FanSensorsMissing { get; private set; }

    public IReadOnlyList<SysInfoDeviceCandidate> Candidates(string card) =>
        _candidates.TryGetValue(card, out var c) ? c : Array.Empty<SysInfoDeviceCandidate>();

    private OpenTurzx.Core.Telemetry.NetUnitMode _netUnitMode;

    public OpenTurzx.Core.Telemetry.NetUnitMode NetUnitMode
    {
        get => _netUnitMode;
        set
        {
            if (_netUnitMode != value)
            {
                _netUnitMode = value;
                Refresh();
            }
        }
    }

    public void Refresh()
    {
        var groups = new List<SysInfoGroup>();
        Add(groups, "sysinfo.group.cpu", 0, Cpu());
        Add(groups, "sysinfo.group.gpu", 0, Gpu());
        Add(groups, "sysinfo.group.fans", 0, Fans(), "fans");
        Add(groups, "sysinfo.group.mb", 1, Motherboard());
        Add(groups, "sysinfo.group.ram", 1, Ram());
        Add(groups, "sysinfo.group.storage", 1, Storage(), "storage");
        Add(groups, "sysinfo.group.network", 1, Network(), "network");

        var sig = string.Join("\n", groups.Select(g => g.TitleKey + "\t" + g.HiddenCount + "\t" + string.Join("\t", g.Rows.Select(r => r.LabelKey + "=" + r.Text + r.Value + "|" + r.Fraction))));
        if (sig == _signature)
        {
            return;
        }

        _signature = sig;
        Groups = groups;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Groups)));
    }

    // A card with every device hidden stays (empty rows + hidden count) so the view can show the empty-state line.
    private void Add(List<SysInfoGroup> groups, string title, int column, List<SysInfoRow> rows, string? card = null)
    {
        var hidden = card is null ? 0 : _visibility?.HiddenCount(card) ?? 0;
        if (rows.Count > 0 || hidden > 0)
        {
            groups.Add(new SysInfoGroup(title, column, rows, hidden, card is not null && _shown.TryGetValue(card, out var d) ? d : null));
        }
    }

    // Rows of the devices the visibility model lets through (all of them without a model).
    private List<SysInfoRow> Visible(string card, List<(SysInfoDeviceCandidate Device, List<SysInfoRow> Rows)> items, bool fanSensorsPresent = true)
    {
        _visibility?.Evaluate(card, items.Select(i => i.Device).ToList(), fanSensorsPresent);
        _candidates[card] = items.Select(i => i.Device).ToList();
        _shown[card] = items.Where(i => _visibility?.IsVisible(i.Device.Id) ?? true).Select(i => (i.Device.Id, i.Rows.Count)).ToList();
        return items.Where(i => _visibility?.IsVisible(i.Device.Id) ?? true).SelectMany(i => i.Rows).ToList();
    }

    private List<SysInfoRow> Cpu()
    {
        var rows = new List<SysInfoRow>();
        if (_source.Get("cpu.model.full") is string name && name.Length > 0)
        {
            rows.Add(new SysInfoRow(null, name));
        }

        Row(rows, "sysinfo.label.load", Num(_source.Get("cpu.load")), "%", v => Whole(v), v => v / 100);
        Row(rows, "sysinfo.label.maxcore", Num(_source.Get("cpu.max.load")), "%", v => Whole(v), v => v / 100);
        Row(rows, "sysinfo.label.clock", Num(_source.Get("cpu.clock")), "MHz", v => Whole(v), v => Peak("cpu.clock", v));
        Row(rows, "sysinfo.label.temp", Num(_source.Get("cpu.temp")), TempUnit, v => TempNum(v), v => v / 100);

        var ccd1 = Num(_source.Get("cpu.ccd1.temp"));
        var ccd2 = Num(_source.Get("cpu.ccd2.temp"));
        if (ccd1 is { } c1 && ccd2 is { } c2)
        {
            rows.Add(new SysInfoRow("sysinfo.label.ccd", TempNum(c1) + " / " + TempNum(c2), TempUnit, Clamp(Math.Max(c1, c2) / 100)));
        }
        else if (ccd1 is { } c1only)
        {
            Row(rows, "sysinfo.label.ccd", c1only, TempUnit, v => TempNum(v), v => v / 100);
        }

        Row(rows, "sysinfo.label.power", Num(_source.Get("cpu.power")), "W", v => Whole(v), v => Peak("cpu.power", v));
        Row(rows, "sysinfo.label.voltage", Num(_source.Get("cpu.voltage")), "V", v => Fmt(v, "0.00"), v => v / 2.0);
        return rows;
    }

    private List<SysInfoRow> Gpu()
    {
        var used = Num(_source.Get("gpu.mem.used"));
        var total = used + Num(_source.Get("gpu.mem.free"));
        var mem = used is { } u && total is { } t ? (Used: u / 1024, Total: t / 1024) : ((double Used, double Total)?)null;

        var rows = new List<SysInfoRow>();
        if (_source.Get("gpu.model.full") is string name && name.Length > 0)
        {
            double dispTotal = mem is { } m0 ? (m0.Total >= 2.0 ? Math.Ceiling(m0.Total - 0.15) : m0.Total) : 0;
            rows.Add(new SysInfoRow(null, mem is not null ? name + Dot + Fmt(dispTotal, "0.#") + Nbsp + "GiB" : name));
        }

        Row(rows, "sysinfo.label.load", Num(_source.Get("gpu.load")), "%", v => Whole(v), v => v / 100);
        Row(rows, "sysinfo.label.video", Num(_source.Get("gpu.video.load")), "%", v => Whole(v), v => v / 100);
        Row(rows, "sysinfo.label.clock", Num(_source.Get("gpu.clock")), "MHz", v => Whole(v), v => Peak("gpu.clock", v));
        Row(rows, "sysinfo.label.vramclock", Num(_source.Get("gpu.mem.clock")), "MHz", v => Whole(v), v => Peak("gpu.mem.clock", v));
        Row(rows, "sysinfo.label.temp", Num(_source.Get("gpu.temp")), TempUnit, v => TempNum(v), v => v / 100);

        var hot = Num(_source.Get("gpu.hotspot"));
        var memT = Num(_source.Get("gpu.mem.temp"));
        if (hot is { } h && memT is { } mt)
        {
            rows.Add(new SysInfoRow("sysinfo.label.hotspot", TempNum(h) + " / " + TempNum(mt), TempUnit, Clamp(Math.Max(h, mt) / 100)));
        }
        else if (hot is { } honly)
        {
            Row(rows, "sysinfo.label.hotspot", honly, TempUnit, v => TempNum(v), v => v / 100);
        }
        else if (memT is { } mtonly)
        {
            Row(rows, "sysinfo.label.hotspot", mtonly, TempUnit, v => TempNum(v), v => v / 100);
        }

        Row(rows, "sysinfo.label.power", Num(_source.Get("gpu.power")), "W", v => Whole(v), v => Peak("gpu.power", v));
        var gpuFanRpm = Num(_source.Get("gpu.fan"));
        var gpuFanPct = Num(_source.Get("gpu.fan.pct"));
        if (gpuFanRpm is { } rpm)
        {
            double frac = gpuFanPct is { } pct ? Clamp(pct / 100.0) : Clamp(Peak("gpu.fan", rpm));
            rows.Add(new SysInfoRow("sysinfo.label.fanpct", Whole(rpm), "RPM", frac));
        }
        else if (gpuFanPct is { } pctOnly)
        {
            Row(rows, "sysinfo.label.fanpct", pctOnly, "%", v => Whole(v), v => v / 100);
        }

        if (mem is { } m)
        {
            rows.Add(new SysInfoRow("sysinfo.label.mem.used", Fmt(m.Used, "0.#"), "GiB", m.Total > 0 ? Clamp(m.Used / m.Total) : null));
        }

        return rows;
    }

    private List<SysInfoRow> Motherboard()
    {
        var rows = new List<SysInfoRow>();
        Row(rows, "sysinfo.label.vrm", Num(_source.Get("mb.vrm.temp")), TempUnit, v => TempNum(v), v => v / 100);
        Row(rows, "sysinfo.label.pch", Num(_source.Get("mb.chipset.temp")), TempUnit, v => TempNum(v), v => v / 100);
        return rows;
    }

    private List<SysInfoRow> Ram()
    {
        var rows = new List<SysInfoRow>();
        if (_source.Get("ram.modules") is string mods)
        {
            foreach (var line in Lines(mods))
            {
                rows.Add(new SysInfoRow(null, Regex.Replace(line, @"\{rated:(\d+)\}", x => _text("info.ram.rated").Replace("{mts}", x.Groups[1].Value))));
            }
        }

        var total = Num(_source.Get("ram.total.gb"));
        var used = Num(_source.Get("ram.used.gb"));
        var free = Num(_source.Get("ram.free.gb")) ?? (total is { } t0 && used is { } u0 ? Math.Max(0, t0 - u0) : (double?)null);
        if (used is { } u && free is { } f)
        {
            rows.Add(new SysInfoRow("sysinfo.ram.usedFree", Fmt(u, "0.0") + " / " + Fmt(f, "0.0"), "GiB", total > 0 ? Clamp(u / total.Value) : null));
        }
        else
        {
            Row(rows, "sysinfo.ram.used", used, "GiB", v => Fmt(v, "0.0"), total > 0 ? v => v / total.Value : null);
        }
        Row(rows, "sysinfo.ram.total", total, "GiB", v => Fmt(v, "0.#"));



        return rows;
    }

    // Source gap: no volume serial yet, so ids fall back to the model (two identical disks collide).
    private List<SysInfoRow> Storage()
    {
        var items = new List<(SysInfoDeviceCandidate, List<SysInfoRow>)>();
        foreach (var d in _source.FixedDrives.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            // disk.info = "model|bus|bytesTotal|diskNumber"; an empty part means unknown.
            var parts = (_source.Get("disk.info", d) as string ?? string.Empty).Split('|');
            string P(int i) => i < parts.Length ? parts[i].Trim() : string.Empty;
            var name = (d + ": " + P(0)).TrimEnd();
            var rows = new List<SysInfoRow>();
            double.TryParse(P(2), NumberStyles.Float, CultureInfo.InvariantCulture, out var bytes);

            var used = Num(_source.Get("disk.volume.used", d));
            rows.Add(new SysInfoRow(null, used is { } u0 ? Whole(u0) : string.Empty, used is null ? string.Empty : "%", used is { } u ? Clamp(u / 100) : null, name));

            var free = used is { } u1 && bytes > 0 ? bytes * (1 - Clamp(u1 / 100)) : (double?)null;
            var temp = P(3).Length > 0 ? Num(_source.Get("disk.temp", P(3))) : null;
            var health = Num(_source.Get("disk.health"));
            if (free is not null || temp is not null || health is not null)
            {
                var ft = free is { } f ? _text("sysinfo.disk.free").Replace("{size}", f >= 1099511627776.0 ? Fmt(f / 1099511627776.0, "0.##") + Nbsp + "TiB" : Fmt(f / 1073741824.0, "0") + Nbsp + "GiB") : string.Empty;
                if (health is { } hv)
                {
                    var ht = _text("sysinfo.disk.health").Replace("{pct}", Whole(hv));
                    ft = ft.Length > 0 ? ft + Dot + ht : ht;
                }
                rows.Add(new SysInfoRow("sysinfo.disk.free", temp is { } t ? TempNum(t) : string.Empty, temp is null ? string.Empty : TempUnit, null, ft));
            }

            items.Add((new SysInfoDeviceCandidate(StableDeviceIds.Disk(P(4), P(0).Length > 0 ? P(0) : d), name, used is not null, used is { } uv ? Whole(uv) + " %" : string.Empty), rows));
        }

        return Visible("storage", items);
    }

    // Source gap: no adapter GUID/MAC/up-state yet; id falls back to the name, "active" = reported link speed.
    private List<SysInfoRow> Network()
    {
        var items = new List<(SysInfoDeviceCandidate, List<SysInfoRow>)>();
        foreach (var line in Lines(_source.Get("net.adapters") as string ?? string.Empty))
        {
            // "name|description|bitsPerSecond"
            var p = line.Split('|');
            var rows = new List<SysInfoRow>();
            var speed = p.Length > 2 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var bps) && bps > 0
                ? (bps >= 1e9 ? Fmt(bps / 1e9, "0.#") + Nbsp + "Gb/s" : Fmt(bps / 1e6, "0") + Nbsp + "Mb/s")
                : null;
            rows.Add(new SysInfoRow(null, string.Join(Dot, p.Take(2).Where(x => x.Length > 0).Concat(speed is null ? Array.Empty<string>() : new[] { speed }))));

            // Throughput (KiB/s) per adapter (sub = adapter name), unit follows NetUnitMode.
            NetRow(rows, "sysinfo.net.down", Num(_source.Get("net.down", p[0])) ?? Num(_source.Get("net.down", "")), "net.down|" + p[0]);
            NetRow(rows, "sysinfo.net.up", Num(_source.Get("net.up", p[0])) ?? Num(_source.Get("net.up", "")), "net.up|" + p[0]);
            items.Add((new SysInfoDeviceCandidate(StableDeviceIds.Adapter(p.Length > 3 ? p[3] : null, p.Length > 4 ? p[4] : null, p[0]), p[0], speed is not null, speed ?? string.Empty), rows));
        }

        return Visible("network", items);
    }

    // No fan sensors at all (driver missing) -> the 6 placeholder rows at 0 RPM; otherwise only the sensors the source reports.
    private List<SysInfoRow> Fans()
    {
        var items = new List<(SysInfoDeviceCandidate, List<SysInfoRow>)>();
        var all = new[]
        {
            ("cpu", "cpu.fan"), ("cpuopt", "fan.cpuopt"), ("pump", "fan.pump"),
            ("case1", "fan.case1"), ("case2", "fan.case2"), ("case3", "fan.case3"), ("case4", "fan.case4"),
            ("case5", "fan.case5"), ("case6", "fan.case6"), ("case7", "fan.case7"), ("case8", "fan.case8"),
        };
        var present = all.Any(f => Num(_source.Get(f.Item2)) is not null);
        foreach (var (label, key) in all)
        {
            var rpm = Num(_source.Get(key));
            if (rpm is null && present)
            {
                continue;
            }

            var rows = new List<SysInfoRow>();
            Row(rows, "sysinfo.fan." + label, rpm ?? 0, "RPM", v => Whole(v), v => Peak(key, v));
            items.Add((new SysInfoDeviceCandidate(StableDeviceIds.Fan(key), _text("sysinfo.fan." + label).ToUpperInvariant(), rpm > 0, Whole(rpm ?? 0) + " RPM"), rows));
        }

        FanSensorsMissing = !present;
        if (_visibility is not null && !present)
        {
            _candidates["fans"] = items.Select(i => i.Item1).ToList();
            _shown["fans"] = items.Select(i => (i.Item1.Id, i.Item2.Count)).ToList();
        }

        return _visibility is null || _visibility.ShowFanPlaceholders(Array.Empty<SysInfoDeviceCandidate>(), present)
            ? items.SelectMany(i => i.Item2).ToList()
            : Visible("fans", items, present);
    }

    // Session peak: fraction = value / highest value seen so far (0 when the peak is 0).
    private double Peak(string key, double v)
    {
        var peak = _peaks.TryGetValue(key, out var old) ? Math.Max(old, v) : v;
        _peaks[key] = peak;
        return peak > 0 ? v / peak : 0;
    }

    private void NetRow(List<SysInfoRow> rows, string label, double? v, string peakKey)
    {
        if (v is { } x)
        {
            var (n, u) = OpenTurzx.Core.Telemetry.NetRate.Scale(x, _netUnitMode);
            rows.Add(new SysInfoRow(label, Fmt(n, "0.#"), u, Clamp(Peak(peakKey, x))));
        }
    }

    private static double Clamp(double f) => Math.Clamp(f, 0, 1);

    private static string[] Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void Row(List<SysInfoRow> rows, string label, double? v, string unit, Func<double, string> num, Func<double, double>? frac = null)
    {
        if (v is { } x)
        {
            rows.Add(new SysInfoRow(label, num(x), unit, frac is null ? null : Clamp(frac(x))));
        }
    }

    private static string Whole(double v) => Fmt(Math.Round(v, MidpointRounding.AwayFromZero), "0");

    private string TempUnit => _source.Fahrenheit ? "°F" : "°C";

    private string TempNum(double v) => Whole(_source.Fahrenheit ? (v * 9 / 5) + 32 : v);
}
