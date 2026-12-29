// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Settings;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// T034 RED: UpdateWindow + "create editor shortcut" button are removed; the Settings page gets an inline
// Set.Update.Enabled CheckBox (update.checkEnabled, default off) in the old Set.General.UpdateCheck slot.
// R1 type/files, R2 page + persistence, R3 shell seams, R4 view-model commands, R5 ui-ids.json, R6 lang packs.
// CheckNow/Result ids and the CheckUpdateNow chain are deliberately KEPT (CEO decision).
[Collection("Views")]
public sealed class T034UpdateWindowRemovalGuardTests
{
    private const string UpdateKey = "update.checkEnabled";
    private const string CheckBoxId = "Set.Update.Enabled";

    private static readonly BindingFlags All =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly string[] RemovedLangKeys =
    // User request 2026-12-03: editor shortcut (Settings bottom row) is allowed again; its guards were removed.
    {
        "set.shortcut.created", "set.shortcut.exists",
        "set.general.updatecheck.label", "set.update.checknow.label", "set.update.result.none",
    };

    // ---------- R1 ----------

    [Fact]
    public void R1_AppAssembly_HasNoUpdateWindowType()
    {
        Assert.Null(typeof(MainWindow).Assembly.GetType("OpenTurzx.App.Views.UpdateWindow"));
        Assert.DoesNotContain(typeof(MainWindow).Assembly.GetTypes(), t => t.Name == "UpdateWindow");
    }

    [Theory]
    [InlineData("UpdateWindow.xaml")]
    [InlineData("UpdateWindow.xaml.cs")]
    public void R1_UpdateWindowSourceFiles_AreDeleted(string file)
    {
        var path = Path.Combine(RepoRoot(), "src", "OpenTurzx.App", "Views", file);
        Assert.False(File.Exists(path), $"{path} must be deleted (T034)");
    }

    // ---------- R2 ----------

    [Fact]
    public void R2_SettingsPage_HasNoEditorShortcutOrUpdateButton_AndUpdateCheckBoxDefaultsOff()
    {
        var store = new FakeAppSettingsStore();
        WithPage(store, window =>
        {
            Assert.Null(LogicalById(window, "Set.General.UpdateCheck"));
            var box = Assert.IsType<CheckBox>(LogicalById(window, CheckBoxId));
            Assert.True(box.IsChecked != true, "update.checkEnabled default must be off");
            Assert.True(box.IsVisible);
        });
    }

    [Fact]
    public void R2_UpdateCheckBox_TogglePersistsTrueThenFalse_ThroughSettingsStore()
    {
        var store = new FakeAppSettingsStore();
        WithPage(store, window =>
        {
            var box = Assert.IsType<CheckBox>(LogicalById(window, CheckBoxId));
            box.IsChecked = true;
            Assert.True(WaitFor(() => store.Read(UpdateKey) == "true", 2000), "checking must write update.checkEnabled=true");
            box.IsChecked = false;
            Assert.True(WaitFor(() => store.Read(UpdateKey) == "false", 2000), "unchecking must write update.checkEnabled=false");
        });
    }

    [Fact]
    public void R2_OldSettingsFileWithCheckEnabledTrue_ShowsCheckBoxChecked_AndRoundTripsOnDisk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t034-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var seed = new SettingsStore(dir);
            seed.Load();
            seed.Model.Set(UpdateKey, JsonNode.Parse("true"));
            seed.Save();

            var real = new SettingsStore(dir);
            real.Load();
            var adapter = new SettingsStoreAdapter(real);
            WithPage(adapter, window =>
            {
                var box = Assert.IsType<CheckBox>(LogicalById(window, CheckBoxId));
                Assert.True(box.IsChecked == true, "old file with update.checkEnabled=true must show the box checked");
                box.IsChecked = false;
                Assert.True(WaitFor(() => adapter.Read(UpdateKey) == "false", 2000));
            });

            var reread = new SettingsStore(dir);
            reread.Load();
            Assert.False(reread.Model.Get(UpdateKey)!.GetValue<bool>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------- R3 ----------

    [Fact]
    public void R3_IShellActions_HasNoOpenUpdateOrCreateEditorShortcut_ButKeepsCheckUpdateNow()
    {
        var t = typeof(IShellActions);
        Assert.Null(t.GetMethod("OpenUpdate", All));
        Assert.NotNull(t.GetMethod("CheckUpdateNow", All));
    }

    [Fact]
    public void R3_IWindowFactory_HasNoShowUpdate_ButKeepsShowWeather()
    {
        var t = typeof(IWindowFactory);
        Assert.Null(t.GetMethod("ShowUpdate", All));
        Assert.NotNull(t.GetMethod("ShowWeather", All));
    }

    [Fact]
    public void R3_ShellActions_HasNoOpenUpdateShowUpdateCreateEditorShortcutOrEditorArg()
    {
        var t = typeof(ShellActions);
        Assert.Null(t.GetMethod("OpenUpdate", All));
        Assert.Null(t.GetMethod("ShowUpdate", All));
        Assert.Null(t.GetField("EditorArg", All));
    }

    // ---------- R4 ----------
    // T632: D4 REVOKED (UD:3, UD:13). Editor-shortcut command + update-check checkbox are REQUIRED (T078 green).
    // Assert PRESENCE, not absence.

    [Fact]
    public void R4_SettingsViewModel_HasCreateEditorShortcutCommand()
    {
        var t = typeof(SettingsViewModel);
        var prop = t.GetProperty("CreateEditorShortcutCommand", All);
        Assert.NotNull(prop);
        Assert.True(prop!.PropertyType.IsAssignableTo(typeof(System.Windows.Input.ICommand)));
    }

    // ---------- R5 ----------
    // T632: Set.EditorShortcut + Set.Update.Enabled IDs are REQUIRED; CheckNow/Result kept.

    [Fact]
    public void R5_UiIds_HaveEditorShortcutAndUpdateCheckAndKeepCheckNowResult()
    {
        var ids = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenTurzx.App.ViewModels", "ui-ids.json")))
            .RootElement.EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.NotEmpty(ids);
        Assert.Contains("Set.EditorShortcut", ids);
        Assert.Contains("Set.Update.Enabled", ids);
        Assert.Contains("Set.Update.CheckNow", ids);
        Assert.Contains("Set.Update.Result", ids);
    }

    // ---------- R6 ----------

    [Fact]
    public void R6_AllLangPacks_HaveNoRemovedKeys()
    {
        var packs = Directory.GetFiles(Path.Combine(RepoRoot(), "lang"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (var pack in packs)
        {
            var keys = JsonDocument.Parse(File.ReadAllText(pack)).RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
            foreach (var k in RemovedLangKeys)
            {
                Assert.False(keys.Contains(k), $"{Path.GetFileName(pack)} must not contain '{k}'");
            }
        }
    }

    [Fact]
    public void R6_AllLangPacks_KeepUpdateEnabledLabel()
    {
        var packs = Directory.GetFiles(Path.Combine(RepoRoot(), "lang"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (var pack in packs)
        {
            var root = JsonDocument.Parse(File.ReadAllText(pack)).RootElement;
            Assert.True(root.TryGetProperty("set.update.enabled.label", out var v) && !string.IsNullOrWhiteSpace(v.GetString()),
                $"{Path.GetFileName(pack)} must keep set.update.enabled.label (checkbox text)");
        }
    }

    // ---------- helpers ----------

    private sealed class NoFans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    private static void WithPage(IAppSettingsStore store, Action<Window> body)
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new NoFans());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return 0; });
        ui.Invoke(() => { body(window); return 0; });
    }

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = "cs" });

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")) && Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Logical(c)) yield return x;
    }

    private static FrameworkElement? LogicalById(DependencyObject root, string id) =>
        Logical(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }
}
