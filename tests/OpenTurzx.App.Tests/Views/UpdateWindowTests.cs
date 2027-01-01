// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public sealed class UpdateWindowTests
{
    private const long MiB = 1048576;

    private static string LangDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "lang");
    }

    private static void With(string lang, ThemeMode mode, Action<UpdateWindow> body)
    {
        var previous = InfoLoc.Shared;
        try
        {
            InfoLoc.Shared = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = lang });
            using var ui = new UiSession();
            var window = (UpdateWindow)ui.ShowOffscreen(() =>
            {
                var w = new UpdateWindow();
                ThemeManager.Apply(mode, w.Resources);
                return w;
            });
            ui.Invoke(() => { Idle(window); body(window); return 0; });
        }
        finally
        {
            InfoLoc.Shared = previous;
        }
    }

    private static void Idle(Window w)
    {
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
    }

    private static T Named<T>(Window w, string name) where T : FrameworkElement => Assert.IsType<T>(w.FindName(name));

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Offer(UpdateWindow w) => w.ShowOffer("0.2.1", "0.2.0", 201 * MiB, "Fixed\n- one\n- two");

    private static List<string> Record(UpdateWindow w)
    {
        var seen = new List<string>();
        w.Skip += (_, _) => seen.Add("Skip");
        w.Later += (_, _) => seen.Add("Later");
        w.Apply += (_, _) => seen.Add("Apply");
        w.Cancel += (_, _) => seen.Add("Cancel");
        w.OpenReleasePage += (_, _) => seen.Add("OpenReleasePage");
        return seen;
    }

    private static string[] VisibleButtons(Window w) =>
        new[] { "SkipButton", "LaterButton", "ApplyButton", "CancelButton", "OpenPageButton" }
            .Where(n => Named<Button>(w, n).IsVisible).ToArray();

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Offer_ShowsVersionsSizeChangelogAndThreeButtons(ThemeMode mode) => With("en", mode, w =>
    {
        Offer(w);
        Idle(w);
        Assert.Equal(620, w.ActualWidth);
        Assert.Equal(530, w.ActualHeight);
        Assert.Equal("Update", w.Title);
        Assert.Equal("Dlg.Update", AutomationProperties.GetAutomationId(w));
        Assert.Equal("Version 0.2.1 is available", Named<TextBlock>(w, "Heading").Text);
        Assert.Equal("Installed version: 0.2.0 · Download size: 201 MiB", Named<TextBlock>(w, "Versions").Text);
        Assert.Equal("What's new", Named<TextBlock>(w, "WhatsNew").Text);
        Assert.Equal("Fixed\n- one\n- two", Named<TextBlock>(w, "Changelog").Text);
        Assert.Equal("The app closes and starts again to finish the update.", Named<TextBlock>(w, "Note").Text);
        Assert.Equal(new[] { "SkipButton", "LaterButton", "ApplyButton" }, VisibleButtons(w));
        Assert.False(Named<ProgressBar>(w, "Bar").IsVisible);
        Assert.False(Named<TextBlock>(w, "ErrorText").IsVisible);
    });

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Progress_ShowsMiBAndPercentOnlyAsBarValue(ThemeMode mode) => With("en", mode, w =>
    {
        Offer(w);
        w.ShowDownloading(84 * MiB, 201 * MiB);
        Idle(w);
        Assert.Equal("Downloading… 84 / 201 MiB", Named<TextBlock>(w, "ProgressText").Text);
        var bar = Named<ProgressBar>(w, "Bar");
        Assert.True(bar.IsVisible);
        Assert.Equal(100, bar.Maximum);
        Assert.Equal(41, bar.Value);
        Assert.Equal(new[] { "CancelButton" }, VisibleButtons(w));
        Assert.Equal("Cancel", Named<Button>(w, "CancelButton").Content);
        Assert.True(Named<TextBlock>(w, "Changelog").IsVisible);

        w.ShowChecking();
        Assert.Equal("Checking", Named<TextBlock>(w, "ProgressText").Text);
        w.ShowPreparing();
        Assert.Equal("Preparing…", Named<TextBlock>(w, "ProgressText").Text);
        Assert.Equal(new[] { "CancelButton" }, VisibleButtons(w));
    });

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Error_ReplacesChangelogAndNote(ThemeMode mode) => With("en", mode, w =>
    {
        Offer(w);
        w.ShowDownloading(MiB, 201 * MiB);
        w.ShowError("The download failed.");
        Idle(w);
        Assert.True(Named<TextBlock>(w, "Heading").IsVisible);
        Assert.True(Named<TextBlock>(w, "Versions").IsVisible);
        Assert.Equal("The download failed.", Named<TextBlock>(w, "ErrorText").Text);
        Assert.True(Named<TextBlock>(w, "ErrorText").IsVisible);
        foreach (var hidden in new[] { "WhatsNew", "Changelog", "Note" }) Assert.False(Named<TextBlock>(w, hidden).IsVisible);
        Assert.False(Named<ProgressBar>(w, "Bar").IsVisible);
        Assert.Equal(new[] { "LaterButton", "OpenPageButton" }, VisibleButtons(w));
        Assert.Equal("Open release page", Named<Button>(w, "OpenPageButton").Content);
    });

    [Theory]
    [InlineData("SkipButton", "Skip", true)]
    [InlineData("LaterButton", "Later", true)]
    [InlineData("ApplyButton", "Apply", false)]
    [InlineData("CancelButton", "Cancel", true)]
    [InlineData("OpenPageButton", "OpenReleasePage", false)]
    public void Buttons_RaiseTheirEvent(string button, string expected, bool closes) => With("en", ThemeMode.Dark, w =>
    {
        Offer(w);
        var seen = Record(w);
        var closed = false;
        w.Closed += (_, _) => closed = true;
        Click(Named<Button>(w, button));
        Assert.Equal(new[] { expected }, seen);
        Assert.Equal(closes, closed);
    });

    [Theory]
    [InlineData("offer", "x", "Later")]
    [InlineData("offer", "esc", "Later")]
    [InlineData("progress", "x", "Cancel")]
    [InlineData("progress", "esc", "Cancel")]
    [InlineData("error", "x", "Later")]
    [InlineData("error", "esc", "Later")]
    public void CloseButtonAndEsc_MeanLaterOrCancel(string state, string how, string expected) => With("en", ThemeMode.Dark, w =>
    {
        Offer(w);
        if (state == "progress") w.ShowDownloading(MiB, 201 * MiB);
        if (state == "error") w.ShowError("The download failed.");
        Idle(w);
        var seen = Record(w);
        var closed = false;
        w.Closed += (_, _) => closed = true;
        if (how == "x") Click(Descendants(w).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Win.Close"));
        else w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
        Assert.Equal(new[] { expected }, seen);
        Assert.True(closed);
    });

    [Fact]
    public void CloseFromCode_RaisesNothing() => With("en", ThemeMode.Dark, w =>
    {
        Offer(w);
        var seen = Record(w);
        w.Close();
        Assert.Empty(seen);
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var x in Descendants(child)) yield return x;
        }
    }

    public static IEnumerable<object[]> Languages() =>
        Directory.GetFiles(LangDir(), "*.json").Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    [Theory]
    [MemberData(nameof(Languages))]
    public void EveryLanguage_Fits(string lang) => With(lang, ThemeMode.Dark, w =>
    {
        Assert.Equal(13, Languages().Count());
        var log = string.Join("\n", Enumerable.Repeat("A change in the new version", 30));
        w.ShowOffer("10.20.30", "10.20.29", 2047 * MiB, log);
        Idle(w);
        AssertFits(w);
        w.ShowDownloading(2000 * MiB, 2047 * MiB);
        Idle(w);
        AssertFits(w);
        Assert.True(Named<TextBlock>(w, "ProgressText").ActualHeight < 28, "progress text wraps");
        w.ShowChecking();
        Idle(w);
        AssertFits(w);
        w.ShowPreparing();
        Idle(w);
        AssertFits(w);
        foreach (var key in new[] { "download", "damaged", "space", "runtime", "editor", "start", "prepare" })
        {
            w.ShowError(new InfoLoc()["update.error." + key]);
            Idle(w);
            AssertFits(w);
        }
    });

    private static void AssertFits(Window w)
    {
        var content = Named<Grid>(w, "Body");
        var buttons = VisibleButtons(w).Select(n => Named<Button>(w, n)).ToArray();
        var previousRight = 0.0;
        foreach (var b in buttons.OrderBy(b => b.TranslatePoint(default, content).X))
        {
            var at = b.TranslatePoint(default, content);
            var label = new FormattedText((string)b.Content, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch), b.FontSize, Brushes.Black, 1.0);
            Assert.True(label.Width <= b.ActualWidth - 8, $"label clipped: {b.Content}");
            Assert.True(at.X >= previousRight, $"buttons overlap at {b.Content}");
            previousRight = at.X + b.ActualWidth;
            Assert.True(previousRight <= content.ActualWidth + 0.5, $"button outside: {b.Content}");
            Assert.True(at.Y + b.ActualHeight <= content.ActualHeight + 0.5, $"button below: {b.Content}");
        }

        if (Named<TextBlock>(w, "Changelog").IsVisible)
            Assert.True(Named<ScrollViewer>(w, "LogScroll").ActualHeight >= 120, "changelog too small");
    }
}
