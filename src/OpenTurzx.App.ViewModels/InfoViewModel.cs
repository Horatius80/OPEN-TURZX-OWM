// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Globalization;
using static OpenTurzx.App.ViewModels.InfoFormat;

namespace OpenTurzx.App.ViewModels;

// S06 read side as the VM sees it. Get returns null for any non-ok status. GetHistory is oldest first.
public interface IInfoTelemetrySource
{
    object? Get(string key, string sub = "");
    IReadOnlyList<object?> GetHistory(string key, string sub, int n);
    // S08 fixed-disk drive letters (unsorted; the VM sorts by letter).
    IReadOnlyList<string> FixedDrives { get; }
    bool SafeMode { get; }
    bool Fahrenheit { get; }
    // S17: disk number whose temperature feeds the disk row (null = none accepted).
    int? TemperatureDiskNumber => 1;
}

// The existing 1 Hz UI tick.
public interface IUiTick
{
    event EventHandler? Tick;
}

public sealed record InfoDiskRing(string Drive, string UsedText, double? UsedFraction);

// S14 sec 2.4: pure view model for the Info dashboard. Updated on the 1 Hz tick.
public sealed class InfoViewModel : INotifyPropertyChanged
{
    private const string Em = "—";
    private const int HistoryLength = 60;
    private const int MaxRings = 4;

    private readonly IInfoTelemetrySource _source;
    private readonly Dictionary<string, object?> _values = new();

    private readonly Func<string, string> _text;

    public InfoViewModel(IInfoTelemetrySource source, IUiTick tick, Func<string, string>? text = null)
    {
        _source = source;
        _text = text ?? (k => k == "info.ram.rated" ? "(rated {mts})" : "Total {gb} GiB");
        tick.Tick += (_, _) => Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // S22: Short = one-line shortened CPU/GPU names; Long (default) = existing wrapped names.
    private bool _shortNames;

    public bool ShortNames
    {
        get => _shortNames;
        set
        {
            if (_shortNames != value)
            {
                _shortNames = value;
                Refresh();
            }
        }
    }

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

    // Reads the S06 snapshot and raises PropertyChanged for changed fields only.
    public void Refresh()
    {
        var s = _source;
        var changed = new List<string>();

        void Set(string name, object? value)
        {
            if (!_values.TryGetValue(name, out var old) || !Equals(old, value))
            {
                _values[name] = value;
                changed.Add(name);
            }
        }

        void Pair(string prefix, string key, string sub, double scale, Func<double, string> fmt)
        {
            var v = Num(s.Get(key, sub));
            Set(prefix + "Text", v is null ? Em : fmt(v.Value));
            Set(prefix + "Fraction", v is null ? null : Clamp(v.Value / scale));
        }

        void Ram(string prefix, double? mb, double? total)
        {
            Set(prefix + "Text", mb is null ? Em : Fmt(mb.Value, "0") + "M");
            Set(prefix + "Fraction", mb is null || total is null || total.Value <= 0 ? null : Clamp(mb.Value / total.Value));
        }

        Set("CpuModelText", Str(s.Get("cpu.model")));
        Set("CpuModelLines", ModelLines(s.Get("cpu.model")));
        Set("ShortMode", _shortNames);
        Pair("CpuLoad", "cpu.load", "", 100, Pct);
        Pair("CpuTemp", "cpu.temp", "", 100, Temp);
        Pair("CpuClock", "cpu.clock", "", 6000, Mhz);
        Pair("CpuFan", "cpu.fan", "", 8000, Rpm);
        var gpuRaw = s.Get("gpu.model");
        Set("GpuModelText", Str(gpuRaw));
        Set("GpuModelLines", ModelLines(WithGpuVramIfLong(gpuRaw, s)));
        Pair("GpuLoad", "gpu.load", "", 100, Pct);
        Pair("GpuTemp", "gpu.temp", "", 100, Temp);
        Pair("GpuClock", "gpu.clock", "", 5000, Mhz);
        Pair("GpuFan", "gpu.fan", "", 8000, Rpm);

        var total = Num(s.Get("ram.total"));
        var totalGb = Num(s.Get("ram.total.gb"));
        var ramModel = Str(s.Get("ram.model"));
        Set("RamTotalText", ramModel != Em ? ramModel : totalGb is null ? Em : Fmt(totalGb.Value, "0") + "G");
        var ramMods = Tip(s.Get("ram.modules"));
        Set("CpuTipText", Tip(s.Get("cpu.model.full")));
        Set("GpuTipText", Tip(s.Get("gpu.model.full")));
        Set("RamTipText", ramMods is null ? null : System.Text.RegularExpressions.Regex.Replace(ramMods, @"\{rated:(\d+)\}", x => _text("info.ram.rated").Replace("{mts}", x.Groups[1].Value)) + "\n" + _text("info.ram.total").Replace("{gb}", totalGb is null ? Em : Fmt(totalGb.Value, "0")));
        Pair("RamLoad", "ram.load", "", 100, Pct);
        Ram("RamFree", Num(s.Get("ram.free")), total);
        Ram("RamUsed", Num(s.Get("ram.used")), total);

        Set("NetUpText", NetText(Num(s.Get("net.up"))));
        Set("NetDownText", NetText(Num(s.Get("net.down"))));
        Set("RamHistory", History(s.GetHistory("ram.load", string.Empty, HistoryLength)));
        Set("NetUpHistory", History(s.GetHistory("net.up", string.Empty, HistoryLength)));
        Set("NetDownHistory", History(s.GetHistory("net.down", string.Empty, HistoryLength)));

        var rings = new List<InfoDiskRing>();
        foreach (var d in s.FixedDrives.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(MaxRings))
        {
            var u = Num(s.Get("disk.volume.used", d));
            rings.Add(new InfoDiskRing(d, u is null ? Em : Pct(u.Value), u is null ? null : Clamp(u.Value / 100)));
        }

        Set("DiskRings", new RingList(rings));
        if (s.TemperatureDiskNumber is { } td) Pair("DiskTemp", "disk.temp", td.ToString(CultureInfo.InvariantCulture), 100, Temp);
        else { Set("DiskTempText", Em); Set("DiskTempFraction", null); }
        Pair("DiskActivity", "disk.activity", "1", 100, Pct);

        Set("CpuPowerText", Opt(s.Get("cpu.power"), v => Fmt(v, "0") + "W"));
        Set("CpuVoltageText", Opt(s.Get("cpu.voltage"), v => Fmt(v, "0.00") + "V"));
        Set("GpuPowerText", Opt(s.Get("gpu.power"), v => Fmt(v, "0") + "W"));
        Set("GpuVoltageText", Opt(s.Get("gpu.voltage"), v => Fmt(v, "0.00") + "V"));
        Set("LimitedSensors", s.SafeMode);

        foreach (var name in changed)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    public string CpuModelText => T("CpuModelText");
    public string CpuModelLines => T("CpuModelLines");
    public string CpuLoadText => T("CpuLoadText");
    public double? CpuLoadFraction => F("CpuLoadFraction");
    public string CpuTempText => T("CpuTempText");
    public double? CpuTempFraction => F("CpuTempFraction");
    public string CpuClockText => T("CpuClockText");
    public double? CpuClockFraction => F("CpuClockFraction");
    public string CpuFanText => T("CpuFanText");
    public double? CpuFanFraction => F("CpuFanFraction");

    public string GpuModelText => T("GpuModelText");
    public string GpuModelLines => T("GpuModelLines");
    public string GpuLoadText => T("GpuLoadText");
    public double? GpuLoadFraction => F("GpuLoadFraction");
    public string GpuTempText => T("GpuTempText");
    public double? GpuTempFraction => F("GpuTempFraction");
    public string GpuClockText => T("GpuClockText");
    public double? GpuClockFraction => F("GpuClockFraction");
    public string GpuFanText => T("GpuFanText");
    public double? GpuFanFraction => F("GpuFanFraction");

    public string RamTotalText => T("RamTotalText");
    public string? CpuTipText => (string?)_values.GetValueOrDefault("CpuTipText");
    public string? GpuTipText => (string?)_values.GetValueOrDefault("GpuTipText");
    public string? RamTipText => (string?)_values.GetValueOrDefault("RamTipText");
    public string RamLoadText => T("RamLoadText");
    public double? RamLoadFraction => F("RamLoadFraction");
    public string RamFreeText => T("RamFreeText");
    public double? RamFreeFraction => F("RamFreeFraction");
    public string RamUsedText => T("RamUsedText");
    public double? RamUsedFraction => F("RamUsedFraction");

    public string NetUpText => T("NetUpText");
    public string NetDownText => T("NetDownText");
    public IReadOnlyList<double?> RamHistory => _values.TryGetValue("RamHistory", out var rh) ? (HistoryList)rh! : HistoryList.Empty;
    public IReadOnlyList<double?> NetUpHistory => _values.TryGetValue("NetUpHistory", out var u) ? (HistoryList)u! : HistoryList.Empty;
    public IReadOnlyList<double?> NetDownHistory => _values.TryGetValue("NetDownHistory", out var d) ? (HistoryList)d! : HistoryList.Empty;

    public IReadOnlyList<InfoDiskRing> DiskRings => _values.TryGetValue("DiskRings", out var r) ? ((RingList)r!).Items : Array.Empty<InfoDiskRing>();
    public string DiskTempText => T("DiskTempText");
    public double? DiskTempFraction => F("DiskTempFraction");
    public string DiskActivityText => T("DiskActivityText");
    public double? DiskActivityFraction => F("DiskActivityFraction");

    public string CpuPowerText => T("CpuPowerText");
    public string CpuVoltageText => T("CpuVoltageText");
    public string GpuPowerText => T("GpuPowerText");
    public string GpuVoltageText => T("GpuVoltageText");
    public bool LimitedSensors => _values.TryGetValue("LimitedSensors", out var v) && v is true;

    private string T(string n) => _values.TryGetValue(n, out var v) && v is string s ? s : Em;

    private double? F(string n) => _values.TryGetValue(n, out var v) ? v as double? : null;

    private static string Pct(double v) => Fmt(Math.Round(v, MidpointRounding.AwayFromZero), "0") + "%";

    private string Temp(double v) =>
        Fmt(Math.Round(_source.Fahrenheit ? (v * 9 / 5) + 32 : v, MidpointRounding.AwayFromZero), "0") + "°";

    private static string Mhz(double v) => Fmt(Math.Round(v, MidpointRounding.AwayFromZero), "0") + "M";

    private static string Rpm(double v) => Fmt(Math.Round(v, MidpointRounding.AwayFromZero), "0") + "R";

    private string NetText(double? kib)
    {
        if (kib is null)
        {
            return Em;
        }

        var (v, u) = OpenTurzx.Core.Telemetry.NetRate.Scale(kib.Value, _netUnitMode);
        return Fmt(v, "0.#") + u;
    }

    private static string Opt(object? raw, Func<double, string> fmt) => Num(raw) is { } v ? fmt(v) : Em;

    private object? WithGpuVramIfLong(object? raw, IInfoTelemetrySource s)
    {
        if (_shortNames || raw is not string name || string.IsNullOrWhiteSpace(name))
        {
            return raw;
        }
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"\b\d+\s*(?:GiB|GB)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            return name;
        }
        var used = Num(s.Get("gpu.mem.used"));
        var free = Num(s.Get("gpu.mem.free"));
        if (used is null || free is null || used.Value + free.Value <= 0)
        {
            return name;
        }
        var totalGib = (int)Math.Round((used.Value + free.Value) / 1024.0, MidpointRounding.AwayFromZero);
        return totalGib > 0 ? $"{name.Trim()} {totalGib}GiB" : name;
    }

    private string ModelLines(object? raw)
    {
        if (_shortNames && raw is string full && full.Trim().Length > 0)
        {
            return full.Trim();
        }

        var (l1, l2) = ModelNameLines.Split(raw as string);
        return l1.Length == 0 ? Em : l2.Length == 0 ? l1 : l1 + "\n" + l2;
    }

    private static string? Tip(object? raw) => raw is string s && !string.IsNullOrWhiteSpace(s) && s != Em ? s : null;

    private static string Str(object? raw) => raw is string s && s.Length > 0 ? s : Em;

    private static double Clamp(double v) => Math.Min(1.0, Math.Max(0.0, v));

    private static HistoryList History(IReadOnlyList<object?> raw) => new(raw.Select(Num));

    // Value-equality wrappers so unchanged history/rings do not raise PropertyChanged.
    private sealed class HistoryList : List<double?>
    {
        public static readonly HistoryList Empty = new(Array.Empty<double?>());

        public HistoryList(IEnumerable<double?> items)
            : base(items)
        {
        }

        public override bool Equals(object? obj) => obj is HistoryList o && this.SequenceEqual(o);

        public override int GetHashCode() => Count;
    }

    private sealed class RingList
    {
        public RingList(List<InfoDiskRing> items) => Items = items;

        public List<InfoDiskRing> Items { get; }

        public override bool Equals(object? obj) => obj is RingList o && Items.SequenceEqual(o.Items);

        public override int GetHashCode() => Items.Count;
    }
}
