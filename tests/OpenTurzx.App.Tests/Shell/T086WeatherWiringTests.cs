// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Reflection;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T086 RED: composition wires the real key tester + IExternalLauncher.OpenUrl into WeatherViewModel.
// Expected seam: internal static class OpenTurzx.App.Shell.WeatherWiring with
//   static WeatherViewModel Build(IWeatherStateSource, IAppSettingsStore, IDialogService,
//                                 WeatherStorage, WeatherService?, IExternalLauncher)
public sealed class T086WeatherWiringTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t086-" + Guid.NewGuid().ToString("N"));

    public T086WeatherWiringTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class PlainProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain;
        public byte[] Unprotect(byte[] cipher) => cipher;
    }

    private sealed class FakeLauncher : IExternalLauncher
    {
        public string? Url;
        public void OpenFolder(string path) { }
        public void OpenUrl(string url) => Url = url;
    }

    private WeatherStorage Storage() => new(_dir, new PlainProtector());

    private WeatherViewModel Build(FakeLauncher launcher)
    {
        Type? t = typeof(WeatherStorageSettingsSink).Assembly.GetType("OpenTurzx.App.Shell.WeatherWiring");
        Assert.NotNull(t);
        MethodInfo? m = t!.GetMethod("Build", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(m);
        object? vm = m!.Invoke(null, new object?[]
        {
            new FakeWeatherStateSource(OpenTurzx.App.ViewModels.WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService(),
            Storage(), null, launcher,
        });
        return Assert.IsType<WeatherViewModel>(vm);
    }

    private static object? Field(object o, string name) =>
        typeof(WeatherViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o);

    [Fact]
    public void ComposedViewModel_HasKeyTesterAndOpenUrl()
    {
        WeatherViewModel vm = Build(new FakeLauncher());
        Assert.NotNull(Field(vm, "_keyTester"));
        Assert.NotNull(Field(vm, "_openUrl"));
    }

    [Fact]
    public void OpenKeyLink_ReachesLauncherWithUrl()
    {
        var launcher = new FakeLauncher();
        WeatherViewModel vm = Build(launcher);
        vm.OpenKeyLink();
        Assert.Equal("https://openweathermap.org/appid", launcher.Url);
    }

    [Fact]
    public void Sink_LoadKey_ReturnsStoredKey()
    {
        WeatherStorage st = Storage();
        st.SaveSettings(st.LoadSettings() with { ApiKey = "abc123" });
        IWeatherSettingsSink sink = new WeatherStorageSettingsSink(st, null);
        Assert.Equal("abc123", sink.LoadKey());
    }

    [Fact]
    public void FreeKeyUrlHost_PassesAboutLinkGate()
    {
        var uri = new Uri("https://openweathermap.org/appid");
        Assert.Contains(uri.Host, OpenTurzx.Core.Shell.NetworkPolicy.AboutLinkHosts, StringComparer.OrdinalIgnoreCase);
    }
}
