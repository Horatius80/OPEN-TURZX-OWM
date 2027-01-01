// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1262 (R7-A6): a project link that cannot be opened leaves a warning.
[Collection("Views")]
public class AboutLinkLogT1262Tests
{
    private sealed class Capture : TraceListener
    {
        public readonly StringBuilder Text = new();
        public override void Write(string? message) => Text.Append(message);
        public override void WriteLine(string? message) => Text.AppendLine(message);
    }

    [Fact]
    public void FailedLinkClick_IsTraced()
    {
        using var ui = new UiSession();
        var capture = new Capture();
        Trace.Listeners.Add(capture);
        try
        {
            var clicked = ui.Invoke(() =>
            {
                var make = typeof(AboutView).GetMethod("MakeLink", BindingFlags.Static | BindingFlags.NonPublic)!;
                // An empty target makes Process.Start throw before anything is launched.
                var link = (Hyperlink)make.Invoke(null, new object[] { "label", "" })!;
                link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
                return true;
            });
            Assert.True(clicked);
        }
        finally
        {
            Trace.Listeners.Remove(capture);
        }

        Assert.Contains("about link not opened: InvalidOperationException", capture.Text.ToString());
    }
}
