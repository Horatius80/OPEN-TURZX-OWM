// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 settings debounce RED end to end: MainWindowHost.Compose (production path) driven via UIA Toggle only,
// off-screen, fake debounce clock. RED: no debounced save and no exit flush reach settings.json.
[Collection("Views")]
public sealed class S08SettingsDebounceE2ERedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s08-debounce-e2e", Guid.NewGuid().ToString("N"));
    private string SettingsDir => Path.Combine(_dir, "settings");
    private string SettingsPath => Path.Combine(SettingsDir, "settings.json");

    public S08SettingsDebounceE2ERedTests()
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsPath, """{"schemaVersion":1,"display":{"units":"metric"}}""");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Bool_toggle_in_production_window_persists_only_after_500ms_debounce()
    {
        var clock = new FakeDebounceClock();
        using var ui = UiSession.OnApplicationThread();
        Window window = OpenSettings(ui, clock);

        ui.Invoke(() => { ToggleControl(window, "Set.General.MsgOnBoot"); return true; });

        clock.Advance(499);
        Assert.NotEqual("true", ReadSetting("shell.msgOnBoot"));
        clock.Advance(1);
        Assert.Equal("true", ReadSetting("shell.msgOnBoot"));
    }

    [Fact]
    public void Pending_bool_change_is_written_on_window_close_without_waiting()
    {
        var clock = new FakeDebounceClock();
        using var ui = UiSession.OnApplicationThread();
        Window window = OpenSettings(ui, clock);

        ui.Invoke(() => { ToggleControl(window, "Set.General.MsgOnBoot"); return true; });
        ui.Invoke(() => { window.Close(); return true; });

        Assert.Equal("true", ReadSetting("shell.msgOnBoot"));
    }

    private Window OpenSettings(UiSession ui, FakeDebounceClock clock)
    {
        var host = MainWindowHost.Compose(SettingsDir, "en", noActivate: true, autostart: null, devices: null,
            useRealLibrary: false, settingsDebounce: clock);
        Window window = ui.Invoke(() =>
        {
            host.Show();
            var field = typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic);
            var shown = field?.GetValue(host) as Window;
            Assert.True(shown is not null, "MainWindowHost.Show must create the MainWindow (S08 settings debounce e2e).");
            return shown!;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return window;
    }

    private static void ToggleControl(Window window, string id)
    {
        window.UpdateLayout();
        AutomationPeer? peer = FindPeer(UIElementAutomationPeer.CreatePeerForElement(window), id);
        Assert.True(peer is not null, $"{id} must be present on the Set page (S09 sec 4).");
        var toggle = peer!.GetPattern(PatternInterface.Toggle) as IToggleProvider;
        Assert.True(toggle is not null, $"{id} must expose the UIA Toggle pattern (S09 R1).");
        toggle!.Toggle();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private string? ReadSetting(string dotted)
    {
        if (!File.Exists(SettingsPath)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        JsonElement node = doc.RootElement;
        foreach (string part in dotted.Split('.'))
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(part, out JsonElement next)) return null;
            node = next;
        }
        return node.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? (node.GetBoolean() ? "true" : "false")
            : node.ToString();
    }

    private static AutomationPeer? FindPeer(AutomationPeer peer, string id) =>
        FindDescendant(peer, p => p.GetAutomationId() == id);

    private static AutomationPeer? FindDescendant(AutomationPeer peer, Func<AutomationPeer, bool> match)
    {
        if (match(peer)) return peer;
        peer.ResetChildrenCache();
        var children = peer.GetChildren();
        if (children is null) return null;
        foreach (var child in children)
        {
            AutomationPeer? hit = FindDescendant(child, match);
            if (hit is not null) return hit;
        }
        return null;
    }
}
