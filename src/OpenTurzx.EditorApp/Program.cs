// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Shell;
using System.Linq;
using System.Windows.Media;
using OpenTurzx.Core.Settings;
using OpenTurzx.Editor;

namespace OpenTurzx.EditorApp;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var (device, theme, parentPid) = ParseArgs(args);
        var suffix = Environment.GetEnvironmentVariable(AppBootstrap.SuffixEnvVar) ?? "";
        using var gate = new SingleInstance(EditorInstanceKey.MutexName(device, suffix), EditorInstanceKey.PipeName(device, suffix));
        if (!gate.TryAcquire())
        {
            return gate.Send("SHOW").ExitCode;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["IconFont"] = new FontFamily("pack://application:,,,/OpenTURZX;component/Assets/Fonts/#FluentSystemIcons-Regular");
        app.Resources["TitleFont"] = new FontFamily("pack://application:,,,/OpenTURZX;component/Assets/Fonts/#Audiowide");
        app.Resources["DashFont"] = new FontFamily("pack://application:,,,/OpenTURZX;component/Assets/Fonts/#Oxanium");
        app.Resources["BodyFont"] = new FontFamily("pack://application:,,,/OpenTURZX;component/Assets/Fonts/#RobotoCondensed SemiLight, pack://application:,,,/OpenTURZX;component/Assets/Fonts/#Noto Sans CJK SC");
        app.Resources["BodyFontRegular"] = new FontFamily("pack://application:,,,/OpenTURZX;component/Assets/Fonts/#RobotoCondensed Book, pack://application:,,,/OpenTURZX;component/Assets/Fonts/#Noto Sans CJK SC");
        var settingsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX");
        var rawStore = new SettingsStore(settingsDir);
        rawStore.Load();
        var settingsStore = new SettingsStoreAdapter(rawStore);
        using var osTheme = new WindowsOsThemeSource();
        var themeCtrl = new ThemeController(osTheme, () => settingsStore.Read("ui.theme") ?? "system", app.Resources);
        var loc = ShellModel.LoadShipped();
        var dialogs = new WindowDialogService(loc);
        var opener = new EditorWindowOpener(
            () => null,
            path => { using var fs = File.OpenRead(path); return new EditorDocument(OpenThemeLoader.Load(fs), new SystemEditorClock()); },
            () => new EditorDocument(new OpenThemeDocument { Name = "Untitled", Canvas = new OpenCanvas { Width = 480, Height = 320 } }, new SystemEditorClock()),
            dialogs,
            loc)
        {
            SettingsStore = settingsStore,
            NetUnitSource = () => Enum.TryParse<OpenTurzx.Core.Telemetry.NetUnitMode>(settingsStore.Read("net.unitMode"), true, out var m) ? m : OpenTurzx.Core.Telemetry.NetUnitMode.Bytes,
            RecoveryFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTURZX", "recovery"),
        };

        var mainPipe = SingleInstance.BuildPipeName() + suffix;
        var mainMutex = SingleInstance.DefaultMutexName + suffix;
        EditorWindow.LibraryReload = id => ApplyViaMainApp(mainMutex, mainPipe, id, loc);

        using var _ = new ParentProcessMonitor(parentPid, () => app.Dispatcher.BeginInvoke(() => { opener.CloseAll(); app.Shutdown(0); }));
        opener.LastClosed += _ => app.Shutdown(0);

        gate.RunServer(cmd =>
        {
            if (cmd == "SHOW")
            {
                app.Dispatcher.BeginInvoke(() => opener.Windows.FirstOrDefault()?.BringToFront());
                return "OK";
            }
            return "ERR";
        });

        app.Startup += (_, _) =>
        {
            if (!string.IsNullOrEmpty(theme)) opener.OpenTheme(theme);
            else opener.OpenNew();
        };
        return app.Run();
    }

    private static string? ApplyViaMainApp(string mainMutex, string mainPipe, string id, LocalizationService loc)
    {
        using var client = new SingleInstance(mainMutex, mainPipe);
        var res = client.Send("APPLY:" + id);
        if (res.ExitCode == 0 && res.Reply == "OK") return null;

        if (!DialogWindow.AskNeedMain(loc)) return null;
        var mainExe = Path.Combine(AppContext.BaseDirectory, "OpenTURZX.exe");
        if (!File.Exists(mainExe)) return "OpenTURZX.exe not found";
        Process.Start(new ProcessStartInfo(mainExe, "--background") { UseShellExecute = false });
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(250);
            var retry = client.Send("APPLY:" + id);
            if (retry.ExitCode == 0 && retry.Reply == "OK") return null;
        }
        return "Main app did not respond";
    }

    private static (string? Device, string? Theme, int ParentPid) ParseArgs(string[] args)
    {
        string? device = null, theme = null;
        int parentPid = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--device" && i + 1 < args.Length) device = args[++i];
            else if (args[i] == "--theme" && i + 1 < args.Length) theme = args[++i];
            else if (args[i] == "--parent-pid" && i + 1 < args.Length && int.TryParse(args[++i], out var pid)) parentPid = pid;
        }
        return (device, theme, parentPid);
    }
}
