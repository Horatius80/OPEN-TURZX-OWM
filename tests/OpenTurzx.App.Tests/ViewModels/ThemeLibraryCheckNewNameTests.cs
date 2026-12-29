// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

// S18 sec 8 "Nový motiv": name rules via ThemeLibraryViewModel.CheckNewName (error kind: empty / invalid chars / exists),
// and the menu request that asks the name first. VM level, fakes only, no window, no dialog.
public class ThemeLibraryCheckNewNameTests
{
    private const string EmptyKey = "edt.dlg.newtheme.err.name.empty";
    private const string InvalidKey = "edt.dlg.newtheme.err.name.invalid";
    private const string ExistsKey = "edt.dlg.newtheme.err.name.exists";
    private static readonly string[] Existing = { "Alpha", "Beta", "Gamma" };

    [Theory]
    [InlineData("", EmptyKey)]
    [InlineData("a/b", InvalidKey)]
    [InlineData("name.", InvalidKey)]
    [InlineData("trail ", InvalidKey)]
    [InlineData("CON", InvalidKey)]
    [InlineData("Alpha", ExistsKey)]
    public void CheckNewName_RejectsName_WithExpectedErrorKind(string name, string expectedKey)
    {
        Assert.Equal(expectedKey, ThemeLibraryViewModel.CheckNewName(name, Existing));
    }

    [Fact]
    public void CheckNewName_AcceptsNewName_ReturnsNoError()
    {
        Assert.Null(ThemeLibraryViewModel.CheckNewName("Delta", Existing));
    }

    [Fact]
    public void MenuNew_RaisesNameRequest_ClosesMenu()
    {
        var device = new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0);
        var lib = new ThemeLibraryViewModel(new FakeDeviceSource(device), new FakeThemeLibrary(Existing), new FakeDialogService());
        int raised = 0;
        lib.NewNameRequested += () => raised++;
        lib.EditMenuOpen = true;

        lib.MenuNewCommand.Execute(null);

        Assert.Equal(1, raised);
        Assert.False(lib.EditMenuOpen);
    }
}
