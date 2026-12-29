// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace OpenTurzx.App.Shell;

// S08 CRASH1: global handlers registered first at startup; crash file + ERROR log line; exit 1 for startup errors.
internal static class CrashHandler
{
    private static string _settingsDir = "";
    private static bool _quiet = true;
    private static int _handling;
    private static bool _smoke;
    public static bool StartupDone { get; set; }
    internal static Func<string, string, bool>? ErrorDialogOverride;
    internal static Action<string, string>? MessageBoxFallbackOverride;
    internal static Action ExitAction = () => Environment.Exit(1);

    public static void Register(Application app, OpenTurzx.Core.Shell.LaunchArgs la)
    {
        _settingsDir = string.IsNullOrEmpty(la.SettingsDir) ? ShellPaths.DefaultSettingsDir() : la.SettingsDir!;
        _smoke = la.Smoke;
        _quiet = la.NoActivate || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AppBootstrap.SuffixEnvVar));
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
            Handle("AppDomain", a.ExceptionObject as Exception ?? new Exception("unknown"), true);
        app.DispatcherUnhandledException += (_, a) =>
        {
            a.Handled = true;
            Handle("Dispatcher", a.Exception, _smoke || !StartupDone);
        };
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            a.SetObserved();
            Handle("Task", a.Exception, _smoke);
        };
    }

    public static void Handle(string source, Exception ex, bool fatal)
    {
        if (fatal && System.Threading.Interlocked.Exchange(ref _handling, 1) == 1) return;
        string? file = null;
        try
        {
            var logs = Path.Combine(_settingsDir, "logs");
            Directory.CreateDirectory(logs);
            var text = Format(ex);
            file = Path.Combine(logs, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
            for (int i = 1; File.Exists(file); i++)
                file = Path.Combine(logs, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + i + ".txt");
            File.WriteAllText(file, source + Environment.NewLine + text, new UTF8Encoding(false));
            using var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logs });
            log.Write(OpenTurzx.Core.Logging.LogLevel.Error, "crash", source + " " + ex.GetType().Name + " (see " + Path.GetFileName(file) + ")");
        }
        catch (Exception) { }
        if (!fatal) return;
        ShowFatal(file);
        ExitAction();
    }

    internal static string FatalText(string? file)
        => "OpenTURZX hit an unexpected error and must close. Details: " + file;

    // Themed Error dialog only on the UI thread of a live WPF app (no marshaling: deadlock risk).
    // MessageBox is used solely when the themed dialog itself fails to build or show.
    internal static void ShowFatal(string? file)
    {
        if (_quiet || Application.Current?.Dispatcher is not { HasShutdownStarted: false } d || !d.CheckAccess()) return;
        var text = FatalText(file);
        try
        {
            if (ErrorDialogOverride is { } o)
            {
                o("OpenTURZX", text);
                return;
            }
            var loc = new OpenTurzx.Core.Localization.LocalizationService(ShellPaths.LocalizationFor(_settingsDir, "en"));
            OpenTurzx.App.Dialogs.DialogWindow.CreateError("OpenTURZX", text, loc, ThemeMode.Light).ShowDialog();
        }
        catch (Exception)
        {
            try
            {
                if (MessageBoxFallbackOverride is { } f) f("OpenTURZX", text);
                else MessageBox.Show(text, "OpenTURZX", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception) { }
        }
    }

    public static string Format(Exception ex)
    {
        var sb = new StringBuilder();
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            sb.Append(e.GetType().FullName).Append(": ").AppendLine(e.Message);
            sb.AppendLine(e.StackTrace ?? "");
            sb.AppendLine("--- inner ---");
        }
        return sb.ToString();
    }
}
