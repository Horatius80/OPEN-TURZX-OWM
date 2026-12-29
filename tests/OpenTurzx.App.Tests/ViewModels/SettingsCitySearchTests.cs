// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T774: city search state of SettingsViewModel (fake search, sink, dialog, store).
public class SettingsCitySearchTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    private static readonly CityResult Praha = new("Praha CZ", 50.0875, 14.4213);
    private static readonly CityResult Brno = new("Brno CZ", 49.1951, 16.6068);
    private static readonly CityResult Ostrava = new("Ostrava CZ", 49.8209, 18.2625);

    private sealed class FakeCitySearch : ICitySearch
    {
        public List<(string Text, string Language)> Calls { get; } = new();

        public Func<Task<CitySearchOutcome>> Answer { get; set; } = () => Task.FromResult(Found());

        public Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct)
        {
            Calls.Add((text, uiLanguage));
            return Answer();
        }
    }

    private sealed class FakeSink : IWeatherSettingsSink
    {
        public bool HasKey { get; set; } = true;

        public bool Fail { get; set; }

        public string SavedCityLabel { get; private set; } = "";

        public List<(string ApiKey, string Units, double Lat, double Lon, string Label)> Saves { get; } = new();

        public void SaveKey(string apiKey) => throw new InvalidOperationException("not expected");

        public string LoadKey() => Key;

        public void SaveSettings(string apiKey, string units, double lat, double lon, string label)
        {
            if (Fail) throw new IOException("disk");
            Saves.Add((apiKey, units, lat, lon, label));
            SavedCityLabel = label;
        }
    }

    private sealed class Rig
    {
        public FakeAppSettingsStore Store { get; } = new();
        public FakeDialogService Dialogs { get; } = new();
        public FakeCitySearch Search { get; } = new();
        public FakeSink Sink { get; } = new();
        public SettingsViewModel Vm { get; }

        public Rig(bool attach = true)
        {
            Store.Write("display.units", "imperial");
            Vm = new SettingsViewModel(Store, new FakeFpsStatusSource(FpsState.Off), Dialogs);
            if (attach) Vm.AttachCitySearch(Search, Sink, () => "cs");
        }

        public async Task SearchFor(params CityResult[] cities)
        {
            Search.Answer = () => Task.FromResult(Found(cities));
            Vm.CitySearchText = "Praha";
            await Vm.SearchCityAsync();
        }
    }

    private static CitySearchOutcome Found(params CityResult[] cities) => new(CitySearchStatus.Found, cities);

    private static void AssertOneNotice(Rig rig, string messageKey)
    {
        var request = Assert.Single(rig.Dialogs.Requests);
        Assert.Equal(new ConfirmRequest("Dlg.Notice", "wx.title", messageKey, DialogButton.Ok, "common.close.btn"), request);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task EmptyText_DoesNothing(string? text)
    {
        var rig = new Rig();
        rig.Vm.CitySearchText = text!;

        await rig.Vm.SearchCityAsync();

        Assert.Empty(rig.Search.Calls);
        Assert.Empty(rig.Dialogs.Requests);
    }

    [Fact]
    public void Typing_NeverSearches_CommandSearchesTrimmedTextInUiLanguage()
    {
        var rig = new Rig();
        rig.Vm.CitySearchText = "  Praha ";
        Assert.Empty(rig.Search.Calls);

        rig.Vm.SearchCityCommand.Execute(null);

        Assert.Equal(("Praha", "cs"), Assert.Single(rig.Search.Calls));
    }

    [Fact]
    public async Task NoKey_NoCallNoDialog()
    {
        var rig = new Rig();
        rig.Sink.HasKey = false;

        await rig.SearchFor(Praha);

        Assert.False(rig.Vm.HasApiKey);
        Assert.Empty(rig.Search.Calls);
        Assert.Empty(rig.Dialogs.Requests);
    }

    [Fact]
    public void CommandBeforeAttach_DoesNotThrow()
    {
        var rig = new Rig(attach: false);
        rig.Vm.CitySearchText = "Praha";

        rig.Vm.SearchCityCommand.Execute(null);

        Assert.False(rig.Vm.HasApiKey);
        Assert.Equal("", rig.Vm.CurrentCityLabel);
        Assert.Empty(rig.Dialogs.Requests);
    }

    [Theory]
    [InlineData(CitySearchStatus.Found, "err.weather.city-not-found.msg")]
    [InlineData(CitySearchStatus.NotFound, "err.weather.city-not-found.msg")]
    [InlineData(CitySearchStatus.Offline, "err.weather.offline.msg")]
    public async Task NoResultOutcome_OneNotice_ClearsSelection(CitySearchStatus status, string messageKey)
    {
        var rig = new Rig();
        await rig.SearchFor(Praha);
        rig.Search.Answer = () => Task.FromResult(new CitySearchOutcome(status, Array.Empty<CityResult>()));

        await rig.Vm.SearchCityAsync();

        AssertOneNotice(rig, messageKey);
        Assert.Empty(rig.Vm.CityResults);
        Assert.Null(rig.Vm.SelectedCity);
        Assert.False(rig.Vm.HasUnsaved && rig.Vm.SelectedCity is not null);
        rig.Vm.SaveCommand.Execute(null);
        Assert.Empty(rig.Sink.Saves);
    }

    [Fact]
    public async Task ThrowingSearch_IsOffline()
    {
        var rig = new Rig();
        rig.Search.Answer = () => Task.FromException<CitySearchOutcome>(new InvalidOperationException("boom"));
        rig.Vm.CitySearchText = "Praha";

        await rig.Vm.SearchCityAsync();

        AssertOneNotice(rig, "err.weather.offline.msg");
    }

    [Fact]
    public async Task ReturnedNoApiKey_ClearsWithoutDialog()
    {
        var rig = new Rig();
        await rig.SearchFor(Praha);
        rig.Search.Answer = () => Task.FromResult(new CitySearchOutcome(CitySearchStatus.NoApiKey, Array.Empty<CityResult>()));

        await rig.Vm.SearchCityAsync();

        Assert.Empty(rig.Vm.CityResults);
        Assert.Null(rig.Vm.SelectedCity);
        Assert.Empty(rig.Dialogs.Requests);
    }

    [Fact]
    public async Task OneResult_IsPreselected()
    {
        var rig = new Rig();

        await rig.SearchFor(Praha);

        Assert.Equal(Praha, Assert.Single(rig.Vm.CityResults));
        Assert.Equal(Praha, rig.Vm.SelectedCity);
        Assert.True(rig.Vm.HasUnsaved);
    }

    [Fact]
    public async Task ThreeResults_NothingChosen()
    {
        var rig = new Rig();

        await rig.SearchFor(Praha, Brno, Ostrava);

        Assert.Equal(new[] { Praha, Brno, Ostrava }, rig.Vm.CityResults);
        Assert.Null(rig.Vm.SelectedCity);
        Assert.False(rig.Vm.HasUnsaved);
        rig.Vm.SelectedCity = new CityResult("Plzeň CZ", 49.7475, 13.3776);
        Assert.Null(rig.Vm.SelectedCity);
    }

    [Fact]
    public async Task RunningSearch_SecondCallIgnored()
    {
        var rig = new Rig();
        var pending = new TaskCompletionSource<CitySearchOutcome>();
        rig.Search.Answer = () => pending.Task;
        rig.Vm.CitySearchText = "Praha";

        var first = rig.Vm.SearchCityAsync();
        await rig.Vm.SearchCityAsync();
        Assert.Single(rig.Search.Calls);

        pending.SetResult(Found(Praha));
        await first;
        await rig.Vm.SearchCityAsync();
        Assert.Equal(2, rig.Search.Calls.Count);
    }

    [Fact]
    public async Task Save_StoresChosenCityOnce_KeepsKeyAndUnits()
    {
        var rig = new Rig();
        await rig.SearchFor(Praha, Brno, Ostrava);
        rig.Vm.SelectedCity = Brno;

        rig.Vm.SaveCommand.Execute(null);
        rig.Vm.SaveCommand.Execute(null);

        Assert.Equal((Key, "imperial", 49.1951, 16.6068, "Brno CZ"), Assert.Single(rig.Sink.Saves));
        Assert.Equal("Brno CZ", rig.Vm.CurrentCityLabel);
        Assert.Equal(Brno, rig.Vm.SelectedCity);
        Assert.False(rig.Vm.HasUnsaved);
    }

    [Fact]
    public async Task Save_AutoSelectedCity_IsStored()
    {
        var rig = new Rig();
        await rig.SearchFor(Praha);

        rig.Vm.SaveCommand.Execute(null);

        Assert.Equal((Key, "imperial", 50.0875, 14.4213, "Praha CZ"), Assert.Single(rig.Sink.Saves));
    }

    [Fact]
    public async Task Save_WithoutChoice_LeavesStoredCity()
    {
        var rig = new Rig();
        await rig.SearchFor(Praha, Brno, Ostrava);

        rig.Vm.SaveCommand.Execute(null);

        Assert.Empty(rig.Sink.Saves);
    }

    [Fact]
    public async Task Save_SinkFailure_ReportsErrorAndStaysUnsaved()
    {
        var rig = new Rig();
        await rig.SearchFor(Praha);
        rig.Sink.Fail = true;

        rig.Vm.SaveCommand.Execute(null);

        Assert.Equal("set.error.save", rig.Vm.SaveMessage);
        Assert.True(rig.Vm.HasUnsaved);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Exit_WithOnlyChosenCity_Asks(bool yes, int saves)
    {
        var rig = new Rig();
        await rig.SearchFor(Praha);
        rig.Dialogs.Answer = yes;

        Assert.True(await rig.Vm.ConfirmExitAsync());

        Assert.Equal("Dlg.ExitUnsaved", Assert.Single(rig.Dialogs.Requests).DialogId);
        Assert.Equal(saves, rig.Sink.Saves.Count);
        Assert.False(rig.Vm.HasUnsaved);
    }
}
