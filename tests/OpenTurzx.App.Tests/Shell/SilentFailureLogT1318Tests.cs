// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

public sealed class SilentFailureLogT1318Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t1318-app-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private sealed class Lines : TraceListener
    {
        private readonly StringBuilder _text = new();

        public string Text
        {
            get { lock (_text) return _text.ToString(); }
        }

        public override void Write(string? message)
        {
            lock (_text) _text.Append(message);
        }

        public override void WriteLine(string? message)
        {
            lock (_text) _text.AppendLine(message);
        }
    }

    [Fact]
    public void SaveIfPending_Throwing_IsTracedByTypeOnly()
    {
        int logged = 0;
        var store = new SettingsStore(_dir, new SettingsStoreOptions
        {
            // The first failed save is only reported; the second report throws out of Save.
            Log = _ => { if (++logged > 1) throw new InvalidOperationException("secret-detail"); },
        });
        var adapter = new SettingsStoreAdapter(store);
        adapter.Write("language", "en");
        var lines = new Lines();
        Trace.Listeners.Add(lines);
        try
        {
            using (new FileStream(Path.Combine(_dir, "settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                adapter.Write("language", "cs");
                Assert.False(adapter.SaveIfPending());
            }
        }
        finally { Trace.Listeners.Remove(lines); }

        Assert.Equal(2, logged);
        Assert.Contains("Warning: 0 : settings not saved: InvalidOperationException", lines.Text);
        Assert.DoesNotContain("secret-detail", lines.Text);
    }

    [Fact]
    public void VideoPass_Failure_IsTracedByTypeOnly_AndNotThrown()
    {
        var lines = new Lines();
        Trace.Listeners.Add(lines);
        try
        {
            DeviceRuntimeComposer.LocalizeVideos(() => throw new InvalidOperationException("secret-detail"));
        }
        finally { Trace.Listeners.Remove(lines); }

        Assert.Contains("Warning: 0 : theme videos not localized: InvalidOperationException", lines.Text);
        Assert.DoesNotContain("secret-detail", lines.Text);
    }
}
