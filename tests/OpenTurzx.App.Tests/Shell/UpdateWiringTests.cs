// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// The composed main window: refresh icon, new version link, banners and the stored version.
// Every request goes to a fake transport.
[Collection("Views")]
public sealed class UpdateWiringTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "otx-upd-" + Guid.NewGuid().ToString("N"));

    public UpdateWiringTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* temp cleanup only */ }
    }

    [Fact]
    public void StoredVersion_IsShownAfterRestart_AndTheLinkRaisesTheOpenRequest()
    {
        File.WriteAllText(Path.Combine(_dir, "update-state.json"), "{\"availableVersion\":\"99.0.1\"}");
        using var ui = UiSession.OnApplicationThread();
        var host = new MainWindowHost(_dir, "en", noActivate: true);
        int opens = 0;
        host.UpdateOpenRequested += (_, _) => opens++;

        ui.Invoke(() =>
        {
            var handler = new ReleaseHandler("v99.0.1");
            var rail = Compose(host, handler);

            var link = (Button)Bar(host, Open)!;
            Assert.NotNull(link);
            Assert.Equal("Version 99.0.1 is available", ((TextBlock)link.Content).Text);
            Assert.Equal(0, handler.Requests);
            Click(link);
            Assert.Equal(1, opens);
            return true;
        });
    }

    [Theory]
    [InlineData("v99.0.1", null, null, true)]
    [InlineData("v0.0.1", "Banner.CheckLatest", "You have the latest version.", false)]
    [InlineData(null, "Banner.CheckFailed", "Update check failed.", false)]
    public void IconClick_WithChecksOff_MakesOneRequest_AndShowsTheAnswer(string? tag, string? answerId, string? answer, bool link)
    {
        using var ui = UiSession.OnApplicationThread();
        var host = new MainWindowHost(_dir, "en", noActivate: true);
        var handler = new ReleaseHandler(tag);
        RailView? rail = null;

        ui.Invoke(() =>
        {
            rail = Compose(host, handler);
            host.RunAutoUpdateCheck();
            Assert.Equal(0, handler.Requests);
            Click(Named(rail, "UpdateCheck"));
            return true;
        });
        ui.Invoke(() => true); // let the continuation of the check run

        ui.Invoke(() =>
        {
            Assert.Equal(1, handler.Requests);
            Assert.Equal(link, Bar(host, Open) is not null);
            var model = ((MainWindow)Field(host, "_window")!).DataContext;
            var banners = ((BannerViewModel)model.GetType().GetProperty("Banners")!.GetValue(model)!).Banners;
            Assert.Empty(banners);
            foreach (var id in new[] { "Banner.CheckLatest", "Banner.CheckFailed" })
            {
                var status = Bar(host, id);
                Assert.Equal(id == answerId, status is not null);
                if (status is not null) Assert.Equal(answer, AutomationProperties.GetName(status));
            }
            return true;
        });
    }

    // A test host must never open the update window by itself.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyTheRealApp_ListensToTheOpenRequest(bool realApp)
    {
        var host = new MainWindowHost(_dir, "en", noActivate: true, useRealLibrary: realApp);

        Assert.Equal(realApp, Field(host, "UpdateOpenRequested") is not null);
    }

    [Fact]
    public void LinkClick_InTheRealApp_OpensOneOwnedWindow_AndSkipHidesTheLink()
    {
        string library = Directory.CreateDirectory(Path.Combine(_dir, "lib")).FullName;
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{\"schemaVersion\":1,\"themes\":{\"likes\":[],\"libraryDir\":"
            + System.Text.Json.JsonSerializer.Serialize(library) + "}}");
        File.WriteAllText(Path.Combine(_dir, "update-state.json"), "{\"availableVersion\":\"99.0.1\"}");
        var previousFolderOf = ThemeThumbnails.FolderOf;
        using var ui = UiSession.OnApplicationThread();
        try
        {
            var host = new MainWindowHost(_dir, "en", noActivate: true, useRealLibrary: true);
            host.LocatorFactory = () => new NoThemesLocator();
            var activated = new List<Window>();
            var restored = new List<Window>();
            host.ActivateWindow = activated.Add;
            host.RestoreWindowNoActivate = restored.Add;
            var handler = new ReleaseHandler("v99.0.1");

            ui.Invoke(() =>
            {
                Compose(host, handler);
                Assert.Empty(OpenUpdateWindows());
                Click((Button)Bar(host, Open)!);
                return true;
            });
            ui.Invoke(() => true); // let the continuation of the check run

            ui.Invoke(() =>
            {
                UpdateWindow window = Assert.Single(OpenUpdateWindows());
                Assert.Same(Field(host, "_window"), window.Owner);
                Assert.True(window.Left < -10000, "the window must stay off-screen");
                Assert.Equal(1, handler.Requests);

                window.WindowState = WindowState.Minimized;
                Click((Button)Bar(host, Open)!);
                Assert.Same(window, Assert.Single(OpenUpdateWindows()));
                Assert.Same(window, Assert.Single(restored));
                Assert.Empty(activated);

                var skip = (Button)window.FindName("SkipButton");
                Assert.Equal(Visibility.Visible, skip.Visibility);
                Click(skip);
                Assert.Empty(OpenUpdateWindows());
                Assert.Null(Bar(host, Open));
                return true;
            });
        }
        finally
        {
            ThemeThumbnails.FolderOf = previousFolderOf;
            ui.Invoke(() =>
            {
                foreach (UpdateWindow window in OpenUpdateWindows()) window.Close();
                return true;
            });
        }
    }

    private static UpdateWindow[] OpenUpdateWindows() => Application.Current.Windows.OfType<UpdateWindow>().ToArray();

    private sealed class NoThemesLocator : OpenTurzx.Core.Library.IManufacturerThemeLocator
    {
        public IReadOnlyList<string> Find() => Array.Empty<string>();
    }

    private static RailView Compose(MainWindowHost host, HttpMessageHandler handler)
    {
        host.Show();
        var seam = Field(host, "_update")!;
        typeof(UpdateCheckSeam).GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(seam, handler);
        var window = (MainWindow)Field(host, "_window")!;
        return (RailView)typeof(MainWindow).GetField("_rail", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    }

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private static Button Named(RailView rail, string name) => (Button)rail.FindName(name);

    private const string Open = "Banner.NewVersion.Open";

    // The visible element of the footer bar with this id, or null.
    private static FrameworkElement? Bar(MainWindowHost host, string id)
    {
        var window = (MainWindow)Field(host, "_window")!;
        window.UpdateLayout();
        return Descendants(window).OfType<FrameworkElement>()
            .SingleOrDefault(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == id);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var inner in Descendants(child)) yield return inner;
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    // A null tag answers with a server error.
    private sealed class ReleaseHandler(string? tag) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(tag is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tag_name\":\"" + tag + "\"}") });
        }
    }
}
