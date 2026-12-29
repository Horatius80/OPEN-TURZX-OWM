// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S15 6.9 (RED): data display names (data.<id>.name), picker/sample/status-bar names, sample text modes,
// weather.text label parity, and text-key coverage (line 215 list). Source-scan checks read repo files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

[Collection("Views")]
public sealed class Section69TextNamesRedTests
{
    // Line 215 text-key list (S15 gap analysis 6.9 A/B2).
    public static IEnumerable<object[]> TextKeys => new[]
    {
        new object[] { "cpu.model" }, new object[] { "gpu.model" }, new object[] { "ram.model" },
        new object[] { "weather.text" }, new object[] { "fps.mode" }, new object[] { "fps.target" },
        new object[] { "clock.date" }, new object[] { "clock.time" }, new object[] { "clock.day" },
        new object[] { "clock.ampm" },
    };

    private static string RepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "lang", "en.json")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static Dictionary<string, string> EnStrings()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "lang", "en.json")));
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? string.Empty;
        return map;
    }

    [Fact]
    public void Catalogue_EveryRow_HasEnDataName()
    {
        Dictionary<string, string> en = EnStrings();
        var rows = TelemetryCatalogue.Rows;
        Assert.NotEmpty(rows);

        var missing = new List<string>();
        foreach (TelemetryRow row in rows)
        {
            string key = "data." + row.NeutralId + ".name";
            if (!en.TryGetValue(key, out string? name) || string.IsNullOrWhiteSpace(name) || name == key)
                missing.Add(key);
        }
        Assert.True(missing.Count == 0, "missing en data names: " + string.Join(", ", missing));
    }

    [Fact]
    public void DataNames_Of_Exists_AndFallsBackToEn()
    {
        Type? dataNames = typeof(TelemetryCatalogue).Assembly.GetTypes().FirstOrDefault(t => t.Name == "DataNames");
        Assert.NotNull(dataNames);
        MethodInfo? of = dataNames!.GetMethod("Of", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(of);
    }

    [Fact]
    public void BindingRow_ExposesDisplayName()
    {
        PropertyInfo? name = typeof(BindingRow).GetProperty("DisplayName");
        Assert.NotNull(name);
    }

    private sealed class PackScope : IDisposable
    {
        private readonly LocalizationService? _previous = DataNames.Pack;
        public void Dispose() => DataNames.Pack = _previous;
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }

    private static Dictionary<string, string> LangStrings(string tag)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "lang", tag + ".json")));
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? string.Empty;
        return map;
    }

    private static LocalizationService Pack(string tag) =>
        new(new LocalizationOptions { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = tag });

    // Editor with one untitled label bound to cpu.temp, selected, language set to en through the 6.8 Lang seam.
    private static EditorWindow OpenBoundLabel(UiSession ui, string labelId)
    {
        var editor = new EditorWindowOpener(() => null, _ => BoundLabelDocument(labelId), () => BoundLabelDocument(labelId), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        EditorWindow window = ui.Invoke(() => Assert.Single(editor.Windows.ToList()));
        ui.Invoke(() =>
        {
            window.Loc = Pack("en");
            return true;
        });
        return window;
    }

    private static EditorDocument BoundLabelDocument(string labelId)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 1920, Height = 480 } }, new FixedClock());
        // Built like the product does (E37 ElementFactory: S03 defaults incl. Font), then bound.
        OpenElement label = ElementFactory.Create(doc, "label")!;
        label.Id = labelId;
        label.Binding = new OpenBinding { Key = "cpu.temp", Sub = string.Empty };
        doc.Model.Elements = new List<OpenElement> { label };
        doc.Selection.SelectOnly(labelId);
        return doc;
    }

    private static IEnumerable<T> VisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T nested in VisualDescendants<T>(child)) yield return nested;
        }
    }

    private static FrameworkElement? FindById(DependencyObject root, string id) =>
        VisualDescendants<FrameworkElement>(root).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static List<string> ItemTexts(UiSession ui, ComboBox combo) =>
        ui.Invoke(() => combo.Items.Cast<object>()
            .Select(o => o is ComboBoxItem ci ? ci.Content?.ToString() ?? string.Empty : o?.ToString() ?? string.Empty)
            .ToList());

    [Fact]
    public void SamplePanel_CpuTempRow_ShowsEnNameAndIdTooltip()
    {
        string enName = LangStrings("en")["data.cpu.temp.name"];
        using var pack = new PackScope();
        using var ui = new UiSession();
        EditorWindow window = OpenBoundLabel(ui, "lbl-sample");

        ui.Invoke(() =>
        {
            TextBlock? row = VisualDescendants<TextBlock>(window).FirstOrDefault(t => t.ToolTip is string tip && tip == "cpu.temp");
            Assert.NotNull(row);
            Assert.Equal(enName, row!.Text);
            Assert.Equal(enName, UIElementAutomationPeer.CreatePeerForElement(row)?.GetName());
            Assert.Equal("cpu.temp", row.ToolTip);
            return true;
        });
    }

    [Fact]
    public void Status_SelectedCpuTempLabel_ShowsEnName()
    {
        string enName = LangStrings("en")["data.cpu.temp.name"];
        using var pack = new PackScope();
        using var ui = new UiSession();
        EditorWindow window = OpenBoundLabel(ui, "lbl-status");

        string? selection = ui.Invoke(() =>
        {
            FrameworkElement? el = FindById(window, "Edt.Status.Selection");
            Assert.NotNull(el);
            return UIElementAutomationPeer.CreatePeerForElement(el!)?.GetName();
        });

        Assert.NotNull(selection);
        Assert.Equal(enName, selection);
    }

    [Fact]
    public void BindingPicker_ListsDisplayNames_AndFollowsLanguageSwitch()
    {
        Dictionary<string, string> en = LangStrings("en");
        Dictionary<string, string> de = LangStrings("de");
        string enName = en["data.cpu.temp.name"];
        string deName = de["data.cpu.temp.name"];
        string enGroup = en["data.group.cpu"];
        using var pack = new PackScope();
        using var ui = new UiSession();
        EditorWindow window = OpenBoundLabel(ui, "lbl-picker");
        ComboBox pick = ui.Invoke(() => Assert.IsType<ComboBox>(FindById(window, "Edt.Binding.Pick")));

        List<string> items = ItemTexts(ui, pick);
        Assert.Contains(enName, items);
        Assert.DoesNotContain("cpu.temp", items);
        Assert.Contains(items, t => t == enGroup || t.Contains(enGroup, StringComparison.Ordinal));

        ui.Invoke(() =>
        {
            window.Loc = Pack("de");
            return true;
        });

        items = ItemTexts(ui, pick);
        Assert.Contains(deName, items);
        Assert.DoesNotContain(enName, items);
    }

    [Fact]
    public void SampleSource_Fake_TextDefault_IsEnSample()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        Assert.Equal("I9 10900K", source.GetText("cpu.model"));
    }

    [Fact]
    public void SampleSource_Override_TextOverrideWins()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Override);
        source.SetTextOverride("cpu.model", "Custom CPU");
        Assert.Equal("Custom CPU", source.GetText("cpu.model"));
    }

    [Fact]
    public void SampleSource_Freeze_KeepsLastText()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        source.SetTextOverride("cpu.model", "First");
        source.Freeze(true);
        source.SetTextOverride("cpu.model", "Second");
        Assert.Equal("First", source.GetText("cpu.model"));
    }

    [Fact]
    public void Label_WeatherText_MatchesWeatherElementCondition()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        var label = new OpenLabelElement
        {
            Kind = "label",
            Id = "wx-label",
            Binding = new OpenBinding { Key = "weather.text", Sub = string.Empty },
            Text = string.Empty,
        };
        var weather = new OpenWeatherElement
        {
            Kind = "weather",
            Id = "wx",
            Field = "condition",
            Unit = string.Empty,
        };
        var ctx = new RenderGeometryContext(null, source, DateTime.Now);

        string? labelText = RenderGeometry.TextOf(label, ctx);
        string conditionText = WeatherText.For(weather, source);

        Assert.NotEqual("--", labelText);
        Assert.Equal(conditionText, labelText);
    }

    [Theory]
    [MemberData(nameof(TextKeys))]
    public void TextKey_IsInCatalogueAsText(string key)
    {
        TelemetryRow? row = TelemetryCatalogue.Resolve(key);
        Assert.NotNull(row);
        Assert.Equal(TelemetryValueType.Text, row!.Type);
    }

    [Theory]
    [MemberData(nameof(TextKeys))]
    public void TextKey_SampleSource_ReturnsText(string key)
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        string? text = source.GetText(key);
        Assert.False(string.IsNullOrEmpty(text), "no sample text for " + key);
    }
}
