// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Helper;
using Xunit;
using CoreWeather = OpenTurzx.Core.Weather;
using Lib = OpenTurzx.Core.Library;

namespace OpenTurzx.App.Tests.Shell;

public sealed class LiveSeamsT1308Tests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "t1308-" + Guid.NewGuid().ToString("N"));

    public LiveSeamsT1308Tests() => Directory.CreateDirectory(_base);

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private sealed class Lines : TraceListener
    {
        private readonly StringBuilder _text = new();
        public string Text { get { lock (_text) return _text.ToString(); } }
        public override void Write(string? message) { lock (_text) _text.Append(message); }
        public override void WriteLine(string? message) { lock (_text) _text.AppendLine(message); }
    }

    private sealed class ListLog : CoreWeather.IWeatherLog
    {
        public List<string> Entries { get; } = new();
        public void Write(string line) => Entries.Add(line);
    }

    [Theory]
    [InlineData(false, "ArgumentException")]
    [InlineData(true, "FileNotFoundException")]
    public void Launch_TaskHelperAlreadyGone_FallsBackToRunasAndLogsTheType(bool missingFile, string type)
    {
        Exception error = missingFile ? new FileNotFoundException("detail") : new ArgumentException("detail");
        var runas = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(new LauncherFakeProcess(7), 0));
        var sut = new PermanentTaskElevatedLauncher(runas, () => new PermanentHelperProbe(true, "ok"), (_, _) => throw error, "task");
        var lines = new Lines();
        Trace.Listeners.Add(lines);
        try
        {
            ElevatedLaunchResult result = sut.Launch(new ElevatedLaunchRequest("helper.exe", "args"));

            Assert.Single(runas.Requests);
            Assert.Equal(7, result.Process!.ProcessId);
            Assert.Contains("Warning: 0 : helper task not used: " + type, lines.Text);
            Assert.DoesNotContain("detail", lines.Text);
        }
        finally { Trace.Listeners.Remove(lines); }
    }

    [Fact]
    public void DisplayUnits_RepeatedFailure_IsLoggedOnce()
    {
        var log = new ListLog();
        var errors = new WeatherErrorOnce(log);

        WeatherLiveComposer.ApplyDisplayUnits(null!, _base, errors);
        WeatherLiveComposer.ApplyDisplayUnits(null!, _base, errors);

        Assert.Equal(new[] { "weather display units not applied: NullReferenceException" }, log.Entries);
    }

    [Fact]
    public void HasContentHash_OneDeniedHashFile_DoesNotEndTheScan()
    {
        string denied = Theme("a-denied", "0000");
        Theme("b-good", "feed");
        var file = new FileInfo(denied);
        FileSecurity security = file.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        security.AddAccessRule(rule);
        file.SetAccessControl(security);
        var lines = new Lines();
        Trace.Listeners.Add(lines);
        try
        {
            var source = new LibraryThemeSource(new Lib.ThemeLibrary(_base), _base);

            Assert.True(source.HasContentHash("feed"));
            Assert.False(source.HasContentHash("beef"));
            Assert.Contains("Warning: 0 : theme hash not readable: UnauthorizedAccessException", lines.Text);
        }
        finally
        {
            Trace.Listeners.Remove(lines);
            security.RemoveAccessRule(rule);
            file.SetAccessControl(security);
        }
    }

    private string Theme(string id, string hash)
    {
        string folder = Path.Combine(_base, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "theme.json"), "{\"name\":\"" + id + "\"}");
        string file = Path.Combine(folder, "content.sha256");
        File.WriteAllText(file, hash);
        return file;
    }
}
