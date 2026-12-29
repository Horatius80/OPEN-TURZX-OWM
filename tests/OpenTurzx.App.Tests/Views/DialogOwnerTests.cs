// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Localization;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T982: dialogs are centred over the visible app window. The dialog is never shown (ShowOverride), no OS input.
[Collection("Views")]
public class DialogOwnerTests
{
    private static LocalizationService Loc()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "lang", "en.json"))) d = d.Parent;
        return new(new LocalizationOptions
        {
            ShippedDir = Path.Combine(d.FullName, "lang"),
            UserDir = Path.Combine(Path.GetTempPath(), "t982-" + Guid.NewGuid().ToString("N")),
            Setting = "en",
        });
    }

    private static (Window? Owner, WindowStartupLocation Location) Confirm()
    {
        Window? owner = null;
        var location = WindowStartupLocation.Manual;
        var service = new WindowDialogService(Loc())
        {
            ShowOverride = d => { owner = d.Owner; location = d.WindowStartupLocation; d.Close(); },
        };
        service.ConfirmAsync(new ConfirmRequest("t982", "common.close.btn", "dlg.btn.ok", DialogButton.Ok));
        return (owner, location);
    }

    [Fact]
    public void Confirm_VisibleMainWindow_IsOwner_CenterOwner()
    {
        using var ui = UiSession.OnApplicationThread();
        var main = ui.ShowOffscreen(() => new Window { Width = 400, Height = 300 });
        ui.Invoke(() =>
        {
            Application.Current.MainWindow = main;
            var (owner, location) = Confirm();
            Assert.Same(main, owner);
            Assert.Equal(WindowStartupLocation.CenterOwner, location);
            return true;
        });
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("neverShown")]
    [InlineData("hidden")]
    [InlineData("closed")]
    public void Confirm_NoUsableMainWindow_NoOwner_CenterScreen(string state)
    {
        using var ui = UiSession.OnApplicationThread();
        var main = ui.ShowOffscreen(() => new Window { Width = 400, Height = 300 });
        ui.Invoke(() =>
        {
            if (state == "hidden") main.Hide();
            else main.Close();
            Application.Current.MainWindow = state switch
            {
                "missing" => null,
                "neverShown" => new Window(),
                _ => main,
            };
            var (owner, location) = Confirm();
            Assert.Null(owner);
            Assert.Equal(WindowStartupLocation.CenterScreen, location);
            return true;
        });
    }
}
