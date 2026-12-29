// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Logging;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 6.3 + audit causes 4-5: production composer takes the resolved settings dir and owns <settingsDir>\logs.
// RED: DeviceRuntimeComposer.Create(dir, compose) is a stub that never calls compose. Temp dirs + capture seam only;
// never reaches real devices or real %APPDATA%.
public sealed class ProdLoggingSettingsDirTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-app-prodlog-" + Guid.NewGuid().ToString("N"));

    public ProdLoggingSettingsDirTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class CaptureStop : Exception { }

    // Runs the production composer up to the compose seam and returns the options it was given.
    private ComposeOptions? Capture()
    {
        ComposeOptions? captured = null;
        Exception? stop = Record.Exception(() =>
            DeviceRuntimeComposer.Create(_dir, o =>
            {
                captured = o;
                throw new CaptureStop();
            }));
        Assert.IsType<CaptureStop>(stop);
        return captured;
    }

    private string ReadLogs() =>
        string.Concat(Directory.GetFiles(Path.Combine(_dir, "logs"), "app-*.log").Select(f => File.ReadAllText(f)));

    [Fact]
    public void Create_PassesSettingsDirAsSettingsDirAndLibraryDirSettingAsLibraryRoot()
    {
        // S19 1.2: the library root is themes.libraryDir (here a temp path), not <settingsDir>	hemes.
        string lib = Path.Combine(_dir, "lib-from-setting");
        File.WriteAllText(Path.Combine(_dir, "settings.json"),
            "{\"schemaVersion\":1,\"themes\":{\"likes\":[],\"libraryDir\":" + System.Text.Json.JsonSerializer.Serialize(lib) + "}}");
        ComposeOptions? o = Capture();

        Assert.NotNull(o);
        Assert.Equal(Path.GetFullPath(_dir), Path.GetFullPath(o!.SettingsDir));
        Assert.Equal(Path.GetFullPath(lib), Path.GetFullPath(o.LibraryRoot));
    }

    [Fact]
    public void Create_InfoLevel_DropsDebugLines_KeepsInfo()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{\"logging\":{\"level\":\"info\"}}");

        ComposeOptions? o = Capture();

        Assert.NotNull(o);
        Assert.NotNull(o!.Log);
        o.Log!.Write(LogLevel.Debug, "probe", "debug-probe-line");
        o.Log.Write(LogLevel.Info, "probe", "info-probe-line");
        o.Log.Dispose();
        string text = ReadLogs();
        Assert.DoesNotContain("debug-probe-line", text);
        Assert.Contains("info-probe-line", text);
    }
}
