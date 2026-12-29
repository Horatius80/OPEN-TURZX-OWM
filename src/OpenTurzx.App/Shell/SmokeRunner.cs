// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Shell;

// --smoke (test mode only): visits every page, the editor and each Studio dialog once, then exits 0; any exception exits 1.
internal static class SmokeRunner
{
    public static bool Enabled(OpenTurzx.Core.Shell.LaunchArgs la)
        => la.Smoke && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AppBootstrap.SuffixEnvVar));

    public static void Start(Application app, string? settingsDir)
    {
        var log = Path.Combine(string.IsNullOrEmpty(settingsDir) ? Path.GetTempPath() : settingsDir, "smoke.log");
        void Fail(string what, Exception e)
        {
            try { File.AppendAllText(log, DateTime.Now.ToString("O") + " FAIL " + what + ": " + e + Environment.NewLine); } catch (Exception) { }
            Environment.Exit(1);
        }
        app.Dispatcher.BeginInvoke(new Action(() =>
        {
            string step = "start";
            try
            {
                step = "main window";
                AppBootstrap.ShowMainWindow?.Invoke();
                var main = app.Windows.OfType<MainWindow>().FirstOrDefault() ?? throw new InvalidOperationException("MainWindow not created");
                main.UpdateLayout();
                var show = typeof(MainWindow).GetMethod("ShowPage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("ShowPage missing");
                foreach (var name in new[] { "Info", "Device", "Settings" })
                {
                    step = "page " + name;
                    show.Invoke(main, new object[] { Array.IndexOf(new[] { "Info", "Device", "Settings" }, name) });
                    main.UpdateLayout();
                    Flush(app);
                }
                step = "editor";
                var doc = new EditorDocument(new OpenThemeDocument { Name = "Smoke", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new Clock());
                var ed = new Views.EditorWindow(doc, null) { Loc = ShellModel.LoadShipped() };
                ed.ApplyText();
                Offscreen(ed);
                ed.Show(); ed.UpdateLayout(); Flush(app); ed.Close();
                foreach (var (n, make) in new (string, Func<Window>)[]
                {
                    ("About", () => new Views.AboutWindow()),
                    ("NewTheme", () => new NewThemeDialog()),
                    ("SaveChoice", () => new SaveChoiceDialog()),
                    ("TextPrompt", () => new TextPromptDialog()),
                    ("BgColor", () => new BgColorDialog()),
                    ("ColorPicker", () => Host(new ColorPickerControl())),
                    ("FontPicker", () => Host(new FontPickerControl())),
                })
                {
                    step = "dialog " + n;
                    var w = make();
                    Offscreen(w);
                    w.Show(); w.UpdateLayout(); Flush(app); w.Close();
                }
                step = "close";
                main.Close();
                File.AppendAllText(log, DateTime.Now.ToString("O") + " OK" + Environment.NewLine);
                Environment.Exit(0);
            }
            catch (Exception e) { Fail(step, e is System.Reflection.TargetInvocationException { InnerException: { } i } ? i : e); }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static Window Host(UIElement c) => new Window { Content = c, Width = 400, Height = 400 };

    private static void Offscreen(Window w)
    {
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000; w.Top = -32000;
    }

    private static void Flush(Application app)
        => app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private sealed class Clock : IEditorClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }
}
