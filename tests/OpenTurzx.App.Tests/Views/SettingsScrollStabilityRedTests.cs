// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// RED for work/athena-flash-hang.md: SettingsView.UpdateScrollBar toggles PageScroll VerticalScrollBarVisibility
// Hidden<->Auto while RefBox (Viewbox, height depends on viewport width) drives SizeChanged -> layout ping-pong.
// Bounded so a hang fails the test instead of hanging the run: every UI-thread step runs via Task.Run with a
// 2 s Wait; the pump is at most 20 passes; the idle check is a cross-thread ApplicationIdle Invoke with a 2 s Wait.
[Collection("Views")]
public class SettingsScrollStabilityRedTests
{
    private const int Passes = 20;
    private const int StablePasses = 5;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(2);     // per layout pass / idle check
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(30);   // window creation + navigation (cold JIT)

    // T72: one STA session for the whole class (per-case thread start was overhead); each case closes its own window.
    private static readonly Lazy<UiSession> SharedUi = new(() => new UiSession());

    // 1000x640 (the hang case) plus the sweep 980..1060 x 600..700 step 10.
    public static IEnumerable<object[]> Sizes()
    {
        for (var w = 980; w <= 1060; w += 10)
        {
            for (var h = 600; h <= 700; h += 10)
            {
                yield return new object[] { (double)w, (double)h };
            }
        }
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public async Task SettingsPage_ScrollBarVisibility_IsStable_AndDispatcherIdles(double width, double height)
    {
        var ui = SharedUi.Value;
        Window? win = null;
        try
        {
            win = await Bounded(ui, () => ui.ShowOffscreen(() => CreateMainWindow(width, height)), "show window", SetupTimeout);
            await Bounded(ui, () => { UiNavigation.InvokeControl(ui, win, "Nav.Settings"); return true; }, "navigate to Settings", SetupTimeout);

            var scroll = await Bounded(ui, () =>
            {
                win.UpdateLayout();
                var view = Find<SettingsView>((DependencyObject)win.Content);
                Assert.NotNull(view);
                var sv = view!.FindName("PageScroll") as ScrollViewer;
                Assert.NotNull(sv);
                return sv!;
            }, "locate PageScroll", SetupTimeout);

            var sequence = new List<ScrollBarVisibility>();
            for (var pass = 0; pass < Passes; pass++)
            {
                var visibility = await Bounded(ui, () =>
                {
                    win.UpdateLayout();
                    Dispatcher.Yield(DispatcherPriority.Background);
                    return scroll.VerticalScrollBarVisibility;
                }, $"layout pass {pass}");
                sequence.Add(visibility);
            }

            var idle = Task.Run(() => win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle));
            var idleDone = await Task.WhenAny(idle, Task.Delay(StepTimeout));
            Assert.True(ReferenceEquals(idleDone, idle),
                $"dispatcher not idle within {StepTimeout.TotalSeconds} s after {Passes} passes (layout feedback loop)");

            var tail = sequence.TakeLast(StablePasses).ToList();
            Assert.Equal(StablePasses, tail.Count);
            Assert.True(tail.All(v => v == tail[0]),
                $"VerticalScrollBarVisibility flips across last {StablePasses} passes: {string.Join(",", sequence)}");
        }
        finally
        {
            // Bounded close: a pinned UI thread must not hang the run.
            if (win is not null)
            {
                var closing = Task.Run(() => ui.Invoke(() => { win.Close(); return true; }));
                await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(15)));
            }
        }
    }

    // Runs work on the UI thread via UiSession and fails (instead of blocking) if it does not return in time.
    private static async Task<T> Bounded<T>(UiSession ui, Func<T> work, string step, TimeSpan? timeout = null)
    {
        var limit = timeout ?? StepTimeout;
        var task = Task.Run(() => ui.Invoke(work));
        var done = await Task.WhenAny(task, Task.Delay(limit));
        Assert.True(ReferenceEquals(done, task), $"step '{step}' did not return within {limit.TotalSeconds} s (UI thread busy)");
        return await task;
    }

    private static MainWindow CreateMainWindow(double width, double height)
    {
        var dialogs = new FakeDialogService();
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var devices = new DeviceListViewModel(none, dialogs);
        var themes = new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        return new MainWindow(devices, themes, settings, weather, loc) { Width = width, Height = height };
    }

    private static T? Find<T>(DependencyObject d) where T : class
    {
        if (d is T t) return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            if (Find<T>(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
        }
        return null;
    }

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        }
        throw new FileNotFoundException("lang/en.json");
    }
}
