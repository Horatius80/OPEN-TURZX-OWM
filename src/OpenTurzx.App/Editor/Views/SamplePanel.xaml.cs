// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Editor.Views;

// S15 P8: sample-data flyout. Sliders write overrides into the editor TelemetrySampleSource (preview only,
// never into the theme); text rows are kept panel-side (the numeric source has no text channel).
public partial class SamplePanel : UserControl
{
    private sealed record Num(string Group, string Key, double Min, double Max, string Unit, double Def, int Dec)
    {
        public bool IsTemp => Unit == "°C" && (Key.EndsWith("TEMP", StringComparison.OrdinalIgnoreCase) || Key.EndsWith(".temp", StringComparison.OrdinalIgnoreCase) || Key == "gpu.hotspot");
    }

    private static readonly Num[] NumRows =
    {
        // CPU
        new("cpu", "CPUTEMP", 0, 110, "°C", 55, 0), new("cpu", "cpu.ccd1.temp", 0, 110, "°C", 64, 0),
        new("cpu", "cpu.ccd2.temp", 0, 110, "°C", 61, 0), new("cpu", "CPUCLOCK", 0, 6000, "MHz", 4200, 0),
        new("cpu", "CPUCLOCK_G", 0, 6, "GHz", 4.2, 1), new("cpu", "CPULOAD", 0, 100, "%", 37, 0),
        new("cpu", "cpu.max.load", 0, 100, "%", 85, 0), new("cpu", "CPUPWR", 0, 500, "W", 65, 0),
        new("cpu", "CPUFAN", 0, 5000, "rpm", 1450, 0), new("cpu", "CPUVOLTAGE", 0, 2, "V", 1.2, 2),
        // Motherboard & Fans
        new("mb", "mb.vrm.temp", 0, 110, "°C", 48, 0), new("mb", "mb.chipset.temp", 0, 110, "°C", 46, 0),
        new("fan", "WATERPUMP", 0, 8000, "rpm", 2500, 0), new("fan", "CASEFAN1", 0, 8000, "rpm", 900, 0),
        new("fan", "CASEFAN2", 0, 8000, "rpm", 850, 0),
        // GPU
        new("gpu", "GPUTEMP", 0, 110, "°C", 61, 0), new("gpu", "gpu.hotspot", 0, 110, "°C", 72, 0),
        new("gpu", "gpu.mem.temp", 0, 110, "°C", 68, 0), new("gpu", "GPUCLOCK", 0, 3000, "MHz", 1800, 0),
        new("gpu", "GPUCLOCK_G", 0, 3, "GHz", 1.8, 1), new("gpu", "gpu.mem.clock", 0, 15000, "MHz", 11500, 0),
        new("gpu", "GPULOAD", 0, 100, "%", 42, 0), new("gpu", "gpu.video.load", 0, 100, "%", 12, 0),
        new("gpu", "GPUPWR", 0, 500, "W", 120, 0), new("gpu", "GPUFAN", 0, 8000, "rpm", 1200, 0),
        new("gpu", "gpu.fan.pct", 0, 100, "%", 55, 0), new("gpu", "GPUVOLTAGE", 0, 2, "V", 0.9, 2),
        new("gpu", "GPURAM", 0, 24576, "MiB", 2867, 0), new("gpu", "GPURAMLOAD", 0, 100, "%", 35, 0),
        new("gpu", "GPURAMTOTAL", 0, 24576, "MiB", 8192, 0),
        // FPS
        new("fps", "FPS", 0, 240, "fps", 60, 0),
        // RAM
        new("ram", "RAMLOAD", 0, 100, "%", 48, 0), new("ram", "RAM", 0, 65536, "MiB", 15729, 0),
        new("ram", "RAMVALID", 0, 65536, "MiB", 17039, 0), new("ram", "RAMTOTAL", 0, 65536, "MiB", 32768, 0),
        new("ram", "RAM_GB", 0, 64, "GiB", 15.4, 1), new("ram", "RAMVALID_GB", 0, 64, "GiB", 16.6, 1),
        new("ram", "RAMTOTAL_GB", 0, 64, "GiB", 32, 1),
        // Storage / Disk
        new("disk", "DRVLOAD", 0, 100, "%", 23, 0), new("disk", "HDDTEMP", 0, 110, "°C", 38, 0),
        new("disk", "HDDUSED", 0, 100, "%", 56, 0), new("disk", "disk.health", 0, 100, "%", 98, 0),
        new("disk", "disk.read", 0, 7000, "MB/s", 420, 0), new("disk", "disk.write", 0, 7000, "MB/s", 185, 0),
        // Network & Audio
        new("net", "UPSPEED", 0, 1000, "KiB/s", 512, 0), new("net", "DOWNDSPEED", 0, 1000, "KiB/s", 850, 0),
        new("audio", "Volume", 0, 100, "%", 50, 0),
        // Weather
        new("weather", "weather.temp", -30, 50, "°C", 20, 0), new("weather", "weather.humidity", 0, 100, "%", 70, 0),
        new("weather", "weather.pressure", 950, 1050, "hPa", 1015, 0), new("weather", "weather.clouds", 0, 100, "%", 25, 0),
        new("weather", "weather.aqi", 1, 5, "AQI", 1, 0), new("weather", "weather.moon.age", 0, 29.5, "d", 10.8, 1),
    };

    private static readonly (string Key, string Def)[] TextRows =
    {
        ("CPUMODEL", "AMD Ryzen 7 5800X"), ("GPUMODEL", "NVIDIA RTX 3070"), ("RAMMODEL", "DDR4 3600"), ("Weather", ""),
    };

    private static readonly DateTime DefaultClock = new(2020, 12, 31, 12, 0, 0);

    private readonly List<(Num Row, Slider Slider, TextBlock Value)> _sliders = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(TextBlock Header, string Group)> _groupHeaders = new();

    // Re-resolve row names after a live language switch (id stays as tooltip).
    private static string Neutral(string key) => OpenTurzx.Core.Telemetry.TelemetryCatalogue.Resolve(key)?.NeutralId ?? key;

    public void RefreshNames()
    {
        foreach (var (label, key) in _labels) { label.Text = OpenTurzx.Core.Localization.DataNames.Of(key); label.ToolTip = Neutral(key); }
        foreach (var (hdr, grp) in _groupHeaders) hdr.Text = OpenTurzx.Core.Localization.DataNames.GroupOf(grp);
        RefreshUnits();
    }
    private readonly List<(string Key, string Def, TextBox Box)> _texts = new();
    private readonly Dictionary<string, string> _textOverrides = new(StringComparer.Ordinal);
    private TelemetrySampleSource? _source;
    private Func<bool> _fahrenheit = () => false;
    private Func<OpenTurzx.Core.Telemetry.NetUnitMode> _netUnit = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
    private bool _built, _busy;

    public SamplePanel()
    {
        InitializeComponent();
        ResetBtn.Click += (_, _) => ResetAll();
        ClockBox.TextChanged += (_, _) => { if (!_busy) ApplyClock(); };
        Us12hBtn.Checked += (_, _) => UpdateClock();
        Us12hBtn.Unchecked += (_, _) => UpdateClock();
        UpdateClock();
    }

    // Raised after an override changed, so the host re-renders the canvas.
    public event Action? Changed;

    public IReadOnlyDictionary<string, string> TextOverrides => _textOverrides;

    // Binds the panel to the source it overrides; fahrenheit is re-read on every open (display.units seam).
    public void Attach(TelemetrySampleSource source, Func<bool> fahrenheit, Func<OpenTurzx.Core.Telemetry.NetUnitMode>? netUnit = null)
    {
        _source = source;
        _fahrenheit = fahrenheit;
        _netUnit = netUnit ?? (() => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes);
        if (!_built)
        {
            Build();
            // Materialise the template/visual tree while collapsed so rows are reachable (UIA, tests).
            var vis = Visibility;
            Visibility = Visibility.Visible;
            Measure(new Size(400, 2000));
            Visibility = vis;
        }
        else
        {
            RefreshUnits();
        }
    }

    public void Toggle()
    {
        if (Visibility == Visibility.Visible) { Visibility = Visibility.Collapsed; return; }
        RefreshUnits();
        Visibility = Visibility.Visible;
    }

    // Pushes the typed text to the sample source (empty clears, falling back to the source default).
    private void SyncText(string key, string text)
    {
        if (_source is null) return;
        if (text.Length == 0) _source.ClearTextOverride(key); else _source.SetTextOverride(key, text);
    }

    // T431: the untouched weather box mirrors the preview source text (TelemetrySampleSource weather.text),
    // not the localized lang key. Metric == source output; imperial keeps the F suffix of the same text.
    private static string SampleWeatherText(bool fahrenheit) => OpenTurzx.Core.Render.WeatherText.Compose(
        new OpenTurzx.Core.Weather.WeatherReading(OpenTurzx.Core.Weather.WeatherState.Ok, fahrenheit ? 68 : 20, 10, 8, 14, 70, 3.5, "NE", 2, 500, "Sunny", "10d", "Sample City"),
        null, null, fahrenheit);

    private string Weather() => _source?.DefaultWeatherText() ?? SampleWeatherText(_fahrenheit());

    private void Build()
    {
        _built = true;
        _busy = true;
        string? lastGroup = null;
        void AddGroupHeader(string grp)
        {
            var hdr = new TextBlock
            {
                Text = OpenTurzx.Core.Localization.DataNames.GroupOf(grp),
                FontWeight = FontWeights.SemiBold,
                FontSize = 11.5,
                Margin = new Thickness(0, lastGroup is null ? 2 : 10, 0, 3),
            };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "Studio.Text");
            _groupHeaders.Add((hdr, grp));
            Rows.Children.Add(hdr);
            lastGroup = grp;
        }
        foreach (var r in NumRows)
        {
            if (r.Group != lastGroup) AddGroupHeader(r.Group);
            var label = new TextBlock { Text = OpenTurzx.Core.Localization.DataNames.Of(r.Key), ToolTip = Neutral(r.Key), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            _labels.Add((label, r.Key));
            label.SetResourceReference(StyleProperty, "Muted");
            var slider = new Slider { Minimum = r.Min, Maximum = r.Max, Value = r.Def, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(slider, "Edt.Sample.Slider." + r.Key);
            var value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            AutomationProperties.SetAutomationId(value, "Edt.Sample.Value." + r.Key);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(label);
            row.Children.Add(slider);
            row.Children.Add(value);
            Rows.Children.Add(row);
            _sliders.Add((r, slider, value));
            slider.ValueChanged += (_, e) => OnSlider(r, e.NewValue);
        }
        foreach (var (key, fallback) in TextRows)
        {
            string tgrp = key == "Weather" ? "weather" : "models";
            if (tgrp != lastGroup) AddGroupHeader(tgrp);
            string def0 = _source?.GetText(key) ?? fallback;
            string def = key == "Weather" ? Weather() : def0;
            var label = new TextBlock { Text = OpenTurzx.Core.Localization.DataNames.Of(key), ToolTip = Neutral(key), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

            _labels.Add((label, key));
            label.SetResourceReference(StyleProperty, "Muted");
            var box = new TextBox { Text = def };
            box.SetResourceReference(StyleProperty, "EditBox");
            AutomationProperties.SetAutomationId(box, "Edt.Sample.Text." + key);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(box, 1);
            row.Children.Add(label);
            row.Children.Add(box);
            Rows.Children.Add(row);
            _texts.Add((key, def0, box));
            string k = key;
            box.TextChanged += (_, _) =>
            {
                if (_busy) return;
                string d = k == "Weather" ? Weather() : def0;
                if (box.Text.Length == 0 || box.Text == d) _textOverrides.Remove(k); else _textOverrides[k] = box.Text;
                SyncText(k, _textOverrides.TryGetValue(k, out var ov) ? ov : string.Empty);
                Changed?.Invoke();
            };
        }
        ClockBox.Text = DefaultClock.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        _busy = false;
        foreach (var s in _sliders) s.Value.Text = Format(s.Row, s.Slider.Value);
        ApplyClock();
    }

    private string Format(Num r, double v)
    {
        if (r.IsTemp && _fahrenheit())
            return ((int)(32.0 + v * 1.8)).ToString(CultureInfo.InvariantCulture) + " " + r.Unit.Replace('C', 'F');
        // Network rows: the slider stays in KiB/s, only the shown text follows the network unit option.
        if (r.Key is "UPSPEED" or "DOWNDSPEED")
        {
            var (rate, unit) = OpenTurzx.Core.Telemetry.NetRate.Scale(v, _netUnit());
            return rate.ToString(unit[0] == 'K' ? "F0" : "F1", CultureInfo.InvariantCulture) + " " + unit;
        }
        return v.ToString("F" + r.Dec, CultureInfo.InvariantCulture) + " " + r.Unit;
    }

    internal void RefreshUnits()
    {
        foreach (var s in _sliders) s.Value.Text = Format(s.Row, s.Slider.Value);
        // Weather default follows the unit system while the row is not user-overridden.
        foreach (var (key, _, box) in _texts)
        {
            if (key != "Weather" || _textOverrides.ContainsKey(key)) continue;
            _busy = true;
            box.Text = Weather();
            _busy = false;
            SyncText(key, _textOverrides.TryGetValue(key, out var ov) ? ov : string.Empty);
        }
    }

    private void OnSlider(Num r, double raw)
    {
        if (_busy || _source is null) return;
        double v = Math.Round(Math.Max(r.Min, Math.Min(r.Max, raw)), r.Dec);
        foreach (var s in _sliders)
            if (ReferenceEquals(s.Row, r)) s.Value.Text = Format(r, v);
        Override(r.Key, v, v == r.Def);
        if (r.Key == "RAMLOAD")
        {
            const int total = 32768;
            int used = (int)Math.Round(total * v / 100.0);
            Override("RAM", used, v == r.Def);
            Override("RAMVALID", total - used, v == r.Def);
        }
        Changed?.Invoke();
    }

    private void Override(string key, double v, bool isDefault)
    {
        if (isDefault) _source!.ClearOverride(key); else _source!.SetOverride(key, v);
    }

    private void ResetAll()
    {
        if (_source is null) return;
        _busy = true;
        foreach (var (row, slider, value) in _sliders)
        {
            slider.Value = row.Def;
            value.Text = Format(row, row.Def);
            _source.ClearOverride(row.Key);
        }
        _source.ClearOverride("RAM");
        _source.ClearOverride("RAMVALID");
        foreach (var (key, def, box) in _texts) box.Text = key == "Weather" ? Weather() : def;
        _textOverrides.Clear();
        foreach (var (key, _, _) in _texts) SyncText(key, string.Empty);
        _busy = false;
        Changed?.Invoke();
    }

    private void ApplyClock()
    {
        if (_source is null) return;
        if (!DateTime.TryParse(ClockBox.Text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return;
        _source.T = new DateTimeOffset(dt, TimeSpan.Zero);
        UpdateClock();
        Changed?.Invoke();
    }

    private void UpdateClock()
    {
        bool us = Us12hBtn.IsChecked == true;
        TimeModeText.Text = us ? "US 12 h AM/PM" : "EU 24 h";
        if (_source is null) return;
        var t = _source.T.DateTime;
        ClockPreview.Text = us
            ? t.ToString("hh:mm:ss tt", CultureInfo.InvariantCulture)
            : t.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
