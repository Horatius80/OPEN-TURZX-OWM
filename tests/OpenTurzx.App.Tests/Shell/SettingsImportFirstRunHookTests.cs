// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T035 RED (option A): MainWindowHost opens the legacy-import picker once on first run only. Seam (to be added to
// MainWindowHost, like LocatorFactory): internal Func<IFilePicker>? FilePickerFactory { get; set; } used for the ShellActions picker.
[Collection("Views")]
public sealed class SettingsImportFirstRunHookTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-sif-hook-tests", Guid.NewGuid().ToString("N"));

    public SettingsImportFirstRunHookTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { /* temp cleanup */ }
    }

    private sealed class CountingPicker : IFilePicker
    {
        public int Calls;
        public string? Result;
        public string? PickFile(string filter) { Interlocked.Increment(ref Calls); return Result; }
    }

    private sealed class NoDevices : IDeviceSource
    {
        public IReadOnlyList<DeviceInfo> Devices { get; } = new List<DeviceInfo>();
        public event EventHandler? Changed { add { } remove { } }
        public bool Forget(string id) => false;
    }

    private static void InstallPicker(MainWindowHost host, CountingPicker picker)
    {
        PropertyInfo? p = typeof(MainWindowHost).GetProperty("FilePickerFactory", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.True(p is not null && p.PropertyType == typeof(Func<IFilePicker>),
            "missing seam: internal Func<IFilePicker>? MainWindowHost.FilePickerFactory (Adapters.cs, next to LocatorFactory)");
        p!.SetValue(host, new Func<IFilePicker>(() => picker));
    }

    // Shows the host, then lets queued dispatcher work (the first-run BeginInvoke) run before reading the counter.
    private int ShowAndCountPickerCalls(CountingPicker picker, string settings)
    {
        // T1599: Show() and the first-run picker run on the Application's thread, so wait on that dispatcher.
        using var ui = UiSession.OnApplicationThread();
        var host = new MainWindowHost(settings, "en", noActivate: true, deviceSource: new NoDevices());
        InstallPicker(host, picker);
        ui.Invoke(() => { host.Show(); return 0; });
        var sw = Stopwatch.StartNew();
        while (picker.Calls == 0 && sw.ElapsedMilliseconds < 1500)
            ui.Invoke(() => 0);
        ui.Invoke(() => { host.Hide(); return 0; }); // the shared session does not hide untracked windows
        return picker.Calls;
    }

    [Fact]
    public void SettingsImport_FirstRun_NoSettingsJson_PickerInvokedOnce()
    {
        string settings = Path.Combine(_dir, "settings");
        var picker = new CountingPicker { Result = null };
        Assert.Equal(1, ShowAndCountPickerCalls(picker, settings));
    }

    [Fact]
    public void SettingsImport_FirstRun_PickerCancelled_StillCreatesSettings()
    {
        string settings = Path.Combine(_dir, "settings");
        var picker = new CountingPicker { Result = null };
        int calls = ShowAndCountPickerCalls(picker, settings);
        Assert.Equal(1, calls);
        Assert.True(File.Exists(Path.Combine(settings, "settings.json")), "cancelled first-run import must not prevent settings.json creation");
    }

    [Fact]
    public void SettingsImport_ExistingSettingsJson_PickerNeverInvoked()
    {
        string settings = Path.Combine(_dir, "settings");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings, "settings.json"), """{"schemaVersion":2}""");
        var picker = new CountingPicker { Result = null };
        // seam must exist (else the zero below would pass vacuously)
        InstallPicker(new MainWindowHost(settings, "en", noActivate: true, deviceSource: new NoDevices()), new CountingPicker());
        Assert.Equal(0, ShowAndCountPickerCalls(picker, settings));
    }

    [Fact]
    public void SettingsImport_SecondStart_AfterFirstRun_PickerNotInvokedAgain()
    {
        string settings = Path.Combine(_dir, "settings");
        var first = new CountingPicker { Result = null };
        Assert.Equal(1, ShowAndCountPickerCalls(first, settings));
        var second = new CountingPicker { Result = null };
        Assert.Equal(0, ShowAndCountPickerCalls(second, settings));
    }
}
