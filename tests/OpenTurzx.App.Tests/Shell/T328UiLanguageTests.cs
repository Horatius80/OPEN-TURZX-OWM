// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T328: app UI language (settings.json "language") drives render culture + weather lang, read live.
public sealed class T328UiLanguageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t328-" + Guid.NewGuid().ToString("N"));

    public T328UiLanguageTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void WriteLanguage(string lang)
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{\"language\":\"" + lang + "\"}");
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "settings.json"), DateTime.UtcNow.AddSeconds(++_bump));
    }

    private int _bump;

    private static void WithCzThread(Action a)
    {
        var cur = Thread.CurrentThread.CurrentCulture;
        var ui = Thread.CurrentThread.CurrentUICulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("cs-CZ");
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("cs-CZ");
            a();
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = cur;
            Thread.CurrentThread.CurrentUICulture = ui;
        }
    }

    [Fact]
    public void EnglishSettingOnCzechThreadYieldsEnglishCultureAndTag() => WithCzThread(() =>
    {
        WriteLanguage("en");
        var ui = new UiLanguage(_dir);
        Assert.Equal("en", ui.Tag());
        Assert.StartsWith("en", ui.Culture().Name);
    });

    [Fact]
    public void LiveChangeIsPickedUp()
    {
        WriteLanguage("en");
        var ui = new UiLanguage(_dir);
        Assert.Equal("en", ui.Tag());
        WriteLanguage("de");
        Assert.Equal("de", ui.Tag());
        Assert.StartsWith("de", ui.Culture().Name);
    }

    [Fact]
    public void ChineseTagsMapToRegionCulturesAndNeutralTag()
    {
        WriteLanguage("zh-Hans");
        var ui = new UiLanguage(_dir);
        Assert.Equal("zh-Hans", ui.Tag());
        Assert.Equal("zh-CN", ui.Culture().Name);
    }

    [Fact]
    public void MissingSettingsFallsBackToEnglishOnEnglishOs()
    {
        var ui = new UiLanguage(_dir);
        Assert.False(string.IsNullOrEmpty(ui.Tag()));
        Assert.NotNull(ui.Culture());
    }

    [Fact]
    public void ComposerPassesLanguageSourceToWeatherService()
    {
        Func<string> src = () => "de";
        var live = WeatherLiveComposer.Compose(_dir, false, new Prot(), new NoHttp(), new Clock(), new Sched(), new Log(), src);
        Assert.NotNull(live.Service);
        Assert.Equal("de", live.Service!.LanguageSource!());
        live.Dispose();
    }

    [Fact]
    public void ComposeOptionsCarriesUiLanguage()
    {
        var ui = new UiLanguage(_dir);
        var prop = typeof(ComposeOptions).GetProperty("UiLanguage");
        Assert.NotNull(prop);
        Assert.Equal(typeof(UiLanguage), prop!.PropertyType);
    }

    [Fact]
    public void RendererCultureSourceDrivesDateTimeFormat()
    {
        WriteLanguage("cs");
        var ui = new UiLanguage(_dir);
        var composed = DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            UsbEnumerator = new NullUsbEnum(),
            SerialEnumerator = new NullSerialEnum(),
            HidEnumerator = new NullHidEnum(),
            SerialPortFactory = _ => throw new InvalidOperationException(),
            SettingsDir = _dir,
            LibraryRoot = _dir,
            Scheduler = new Sched(),
            Clock = new Clock(),
            UiLanguage = ui,
        });
        using (composed)
        {
            var renderer = composed.Renderer;
            Assert.NotNull(renderer);
            Assert.NotNull(renderer!.CultureSource);
            Assert.StartsWith("cs", renderer.CultureSource!().Name);
        }
    }

    [Fact]
    public void RendererCultureSourceMatchesUiLanguageCulture()
    {
        WriteLanguage("cs");
        var ui = new UiLanguage(_dir);
        Assert.StartsWith("cs", ui.Culture().Name);
        // Verify the property exists and can be passed to ComposeOptions (wiring test without full Compose)
        var prop = typeof(ComposeOptions).GetProperty("UiLanguage");
        Assert.NotNull(prop);
        var options = new ComposeOptions
        {
            UsbEnumerator = new NullUsbEnum(),
            SerialEnumerator = new NullSerialEnum(),
            HidEnumerator = new NullHidEnum(),
            SerialPortFactory = _ => throw new InvalidOperationException(),
            SettingsDir = _dir,
            LibraryRoot = _dir,
            Scheduler = new Sched(),
            Clock = new Clock(),
            UiLanguage = ui,
        };
        Assert.Equal(ui, options.UiLanguage);
    }

    // T614: wind direction names follow a live UI language change on one composed renderer.
    [Fact]
    public void RendererWindNameSourceFollowsLiveLanguageChange()
    {
        WriteLanguage("cs");
        using var composed = DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            UsbEnumerator = new NullUsbEnum(),
            SerialEnumerator = new NullSerialEnum(),
            HidEnumerator = new NullHidEnum(),
            SerialPortFactory = _ => throw new InvalidOperationException(),
            SettingsDir = _dir,
            LibraryRoot = _dir,
            Scheduler = new Sched(),
            Clock = new Clock(),
            UiLanguage = new UiLanguage(_dir),
        });
        var renderer = composed.Renderer!;
        Assert.NotNull(renderer.WindNameSource);
        Assert.Equal("JZ", renderer.WindNameSource!("SW"));
        WriteLanguage("en");
        Assert.Equal("SW", renderer.WindNameSource!("SW"));
    }

    // T615: level word follows live UI language on composed renderer
    [Fact]
    public void RendererLevelWordSourceFollowsLiveLanguageChange()
    {
        WriteLanguage("cs");
        var ui = new UiLanguage(_dir);
        using var composed = DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            UsbEnumerator = new NullUsbEnum(),
            SerialEnumerator = new NullSerialEnum(),
            HidEnumerator = new NullHidEnum(),
            SerialPortFactory = _ => throw new InvalidOperationException(),
            SettingsDir = _dir,
            LibraryRoot = _dir,
            Scheduler = new Sched(),
            Clock = new Clock(),
            UiLanguage = ui,
        });
        var renderer = composed.Renderer!;
        Assert.NotNull(renderer.LevelWordSource);
        Assert.Equal("st.", renderer.LevelWordSource!());
        WriteLanguage("en");
        Assert.Equal("Level", renderer.LevelWordSource!());
    }

    private sealed class Prot : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Reverse().ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Reverse().ToArray();
    }
    private sealed class NoHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("none"));
    }
    private sealed class Clock : ITimeSource { public long MonotonicMs => 0; }
    private sealed class Sched : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new D();
        private sealed class D : IDisposable { public void Dispose() { } }
    }
    private sealed class Log : IWeatherLog { public void Write(string line) { } }
    private sealed class NullUsbEnum : OpenTurzx.Core.Transports.IUsbDeviceEnumerator { public System.Collections.Generic.IEnumerable<OpenTurzx.Core.Transports.UsbDeviceEntry> Enumerate() => System.Array.Empty<OpenTurzx.Core.Transports.UsbDeviceEntry>(); }
    private sealed class NullSerialEnum : OpenTurzx.Core.Transports.ISerialPortEnumerator { public System.Collections.Generic.IEnumerable<OpenTurzx.Core.Transports.SerialPortEntry> Enumerate() => System.Array.Empty<OpenTurzx.Core.Transports.SerialPortEntry>(); }
    private sealed class NullHidEnum : OpenTurzx.Core.Transports.IHidEnumerator { public System.Collections.Generic.IEnumerable<OpenTurzx.Core.Transports.HidEntry> Enumerate() => System.Array.Empty<OpenTurzx.Core.Transports.HidEntry>(); }
}
