// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Text.RegularExpressions;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 sec 1.1 (F-rows, static ids; templated rows use index 0), sec 9, acceptance A01-A03.
public class UiIdRegistryTests
{
    private static readonly string[] RequiredIds =
    {
        "Nav.Device", "Nav.Theme", "Nav.Settings", "Nav.About",
        "Dev.List", "Dev.Row.0", "Dev.Row.0.State", "DevDetail.Name",
        "DevDetail.Display.Rotation", "DevDetail.Display.StartMode", "DevDetail.Display.OfflineMode",
        "Thm.List", "Thm.Item.0", "Thm.Apply", "Thm.Item.0.Like", "Thm.Preview", "Thm.Edit",
        "Set.Section.General", "Set.Section.Update",
        "Wx.Status",
        "Abt.Name", "Abt.Version", "Abt.License", "Abt.Link.Project",
        "Set.Update.Enabled", "Dlg.Update", "Dlg.Update.Skip", "Dlg.Update.Later", "Dlg.Update.Apply", "Dlg.Update.Cancel", "Dlg.Update.OpenPage", "Dlg.Update.Changelog", "Dlg.Update.Progress",
        "DevDetail.Firmware.Choose", "DevDetail.Firmware.Apply",
        "Tray.Show", "Tray.TurnOn", "Tray.Exit", "Tray.ExitOff",
        "Set.General.Autostart", "Set.General.AutostartDelay",
        "Set.General.MsgOnBoot",
        "Dlg.VideoUnavailable", "Set.General.Language",
        "Imp.Source.File", "Imp.Source.Folder", "Imp.List", "Imp.Start",
        "SImp.File", "SImp.Preview", "SImp.Confirm",
        "DevDetail.Display.BurnPrevent",
    };

    // S09 sec 9 id lint (A03).
    private static readonly Regex IdLint = new(@"^[A-Z][A-Za-z0-9]*(\.[A-Za-z0-9]+)+$", RegexOptions.CultureInvariant);

    [Fact]
    public void A01_EveryFRowControlId_ExistsInRegistry()
    {
        var ids = UiIdRegistry.LoadAll();
        Assert.NotEmpty(RequiredIds);
        var missing = RequiredIds.Where(id => !ids.Contains(id)).ToArray();
        Assert.Empty(missing);
    }

    [Fact]
    public void A02_Registry_IsNonEmpty_AndIdsAreUnique()
    {
        var ids = UiIdRegistry.LoadAll();
        Assert.NotEmpty(ids);
        var duplicates = ids.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.Empty(duplicates);
    }

    [Fact]
    public void A03_EveryRegistryId_MatchesIdLintPattern()
    {
        var ids = UiIdRegistry.LoadAll();
        Assert.NotEmpty(ids);
        var invalid = ids.Where(id => !IdLint.IsMatch(id)).ToArray();
        Assert.Empty(invalid);
    }

    [Theory]
    [InlineData("Thm.Apply", true)]
    [InlineData("Dev.Row.<n>", false)]
    [InlineData("nav.device", false)]
    [InlineData("Dlg.Confirm.Ok", true)]
    public void A03_LintPattern_AcceptsStaticIds_RejectsTemplatesAndLowerCase(string id, bool expected)
    {
        Assert.Equal(expected, IdLint.IsMatch(id));
    }
}
