// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Forms;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Settings;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T1057 slice 1 (RED): live language switch through the real SettingsStore + SettingsStoreAdapter.
// Windows are shown off-screen via UiSession.ShowOffscreen; TrayHost.Start is never called.
[Collection("Views")]
public class LanguageLiveSwitchTests
{
    private static readonly string[] ThemeNames = { "1.2_ENGv309" };

    private static LocalizationService Pack(string tag) =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = tag });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new InvalidOperationException("lang/en.json not found above " + AppContext.BaseDirectory);
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lang-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // Real store + adapter; the adapter resolves the pack from the tag it is given (T1057 ALLOWED_ADDITIONS ctor).
    private static SettingsStoreAdapter NewAdapter(string dir, out SettingsStore store)
    {
        store = new SettingsStore(dir);
        return new SettingsStoreAdapter(store, localizationFor: tag => Pack(tag));
    }

    private static (Window Window, SettingsViewModel Settings) ShowSettings(
        UiSession ui, IAppSettingsStore appStore, FakeDialogService dialogs, LocalizationService loc)
    {
        var list = new DeviceListViewModel(new FakeDeviceSource(), dialogs);
        var themes = new ThemeLibraryViewModel(new FakeDeviceSource(), new FakeThemeLibrary(ThemeNames), dialogs);
        var settings = new SettingsViewModel(appStore, new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc));
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return (window, settings);
    }

    private static string? HeaderText(Window window)
    {
        var border = DeviceViewTests.FindElement(window, "Page.Header") as Border;
        return border is null ? null : FirstTextBlock(border)?.Text;
    }

    private static TextBlock? FirstTextBlock(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb) return tb;
            var nested = FirstTextBlock(child);
            if (nested is not null) return nested;
        }

        return null;
    }

    [Fact]
    public void T1_Switch_cs_en_ja_relabels_settings_header_and_info_in_same_window()
    {
        using var ui = new UiSession();
        var dir = TempDir();
        var adapter = NewAdapter(dir, out _);
        var dialogs = new FakeDialogService();
        var (window, _) = ShowSettings(ui, adapter, dialogs, Pack("cs"));

        Assert.Equal("Nastavení", ui.Invoke(() => HeaderText(window)));

        adapter.Write("language", "en");
        Assert.Equal("Settings", ui.Invoke(() => HeaderText(window)));
        Assert.Equal("Temp", InfoLoc.Shared?.Get("ui.info.temp"));

        adapter.Write("language", "ja");
        Assert.Equal("設定", ui.Invoke(() => HeaderText(window)));
        Assert.Equal("温度", InfoLoc.Shared?.Get("ui.info.temp"));

        adapter.Write("language", "cs");
        Assert.Equal("Nastavení", ui.Invoke(() => HeaderText(window)));
        Assert.Equal("Teplota", InfoLoc.Shared?.Get("ui.info.temp"));
    }

    [Fact]
    public void T3_LanguageChanged_fires_once_per_real_change_only()
    {
        var dir = TempDir();
        var adapter = NewAdapter(dir, out _);
        int count = 0;
        Action<SettingsStoreAdapter, LocalizationService> handler = (_, _) => count++;
        SettingsStoreAdapter.LanguageChanged += handler;
        try
        {
            adapter.Write("language", "en");
            Assert.Equal(1, count);

            adapter.Write("language", "en");
            Assert.Equal(1, count);

            adapter.Write("theme", "1.2_ENGv309");
            Assert.Equal(1, count);

            adapter.Write("language", "ja");
            Assert.Equal(2, count);
        }
        finally
        {
            SettingsStoreAdapter.LanguageChanged -= handler;
        }
    }

    [Fact]
    public void T2_Tray_relabel_follows_three_languages()
    {
        using var menu = new ContextMenuStrip();
        foreach (var id in new[] { "Tray.Show", "Tray.Exit" })
        {
            menu.Items.Add(new ToolStripMenuItem(id) { Name = id, Tag = id });
        }

        var keys = new[] { new TrayItem("Tray.Show", "tray.show.label", true), new TrayItem("Tray.Exit", "tray.exit.label", true) };

        TrayHost.Relabel(menu, keys, key => Pack("cs").Get(key));
        Assert.Equal("Zobrazit", menu.Items["Tray.Show"]!.Text);
        Assert.Equal("Ukončit", menu.Items["Tray.Exit"]!.Text);

        TrayHost.Relabel(menu, keys, key => Pack("en").Get(key));
        Assert.Equal("Show", menu.Items["Tray.Show"]!.Text);
        Assert.Equal("Exit", menu.Items["Tray.Exit"]!.Text);

        TrayHost.Relabel(menu, keys, key => Pack("ja").Get(key));
        Assert.Equal("表示", menu.Items["Tray.Show"]!.Text);
        Assert.Equal("終了", menu.Items["Tray.Exit"]!.Text);
    }

    [Fact]
    public void T4_Unsaved_settings_value_survives_language_switch()
    {
        using var ui = new UiSession();
        var dir = TempDir();
        var adapter = NewAdapter(dir, out _);
        var dialogs = new FakeDialogService();
        var (window, settings) = ShowSettings(ui, adapter, dialogs, Pack("cs"));

        var result = ui.Invoke(() => settings.SetPending("Set.General.AutostartDelay", "7"));
        Assert.True(result.Accepted);

        adapter.Write("language", "en");

        Assert.Equal("7", settings.GetValue("Set.General.AutostartDelay"));
        Assert.Equal("Settings", ui.Invoke(() => HeaderText(window)));
    }

    [Fact]
    public void T5_Language_switch_leaves_theme_and_pending_restart_state_unchanged()
    {
        using var ui = new UiSession();
        var dir = TempDir();
        var adapter = NewAdapter(dir, out _);
        var dialogs = new FakeDialogService();
        var (_, settings) = ShowSettings(ui, adapter, dialogs, Pack("cs"));

        var themeBefore = settings.GetValue("Set.General.Theme");
        var restartBefore = settings.HasPendingRestart;

        adapter.Write("language", "ja");

        Assert.Equal(themeBefore, settings.GetValue("Set.General.Theme"));
        Assert.Equal(restartBefore, settings.HasPendingRestart);
    }

    [Fact]
    public void T6_Worker_thread_write_and_write_after_close_do_not_throw()
    {
        using var ui = new UiSession();
        var dir = TempDir();
        var adapter = NewAdapter(dir, out _);
        var dialogs = new FakeDialogService();
        var (window, _) = ShowSettings(ui, adapter, dialogs, Pack("cs"));

        Exception? fromWorker = null;
        var worker = new Thread(() =>
        {
            try { adapter.Write("language", "en"); }
            catch (Exception ex) { fromWorker = ex; }
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "worker write did not finish");
        Assert.Null(fromWorker);
        Assert.Equal("Settings", ui.Invoke(() => HeaderText(window)));

        ui.Invoke(() => { window.Close(); return 0; });
        var afterClose = Record.Exception(() => adapter.Write("language", "ja"));
        Assert.Null(afterClose);
    }

    [Fact]
    public void T7_Language_picked_before_any_tray_start_does_not_throw()
    {
        var dir = TempDir();
        var adapter = NewAdapter(dir, out _);
        var thrown = Record.Exception(() => adapter.Write("language", "ja"));
        Assert.Null(thrown);
    }

    private static string NameOf(Window window, string id) =>
        AutomationProperties.GetName(DeviceViewTests.FindElement(window, id)!);

    private static string TextOf(Window window, string id) =>
        ((TextBlock)DeviceViewTests.FindElement(window, id)!).Text;

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        if (root is TextBlock tb) yield return tb.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var t in Texts(VisualTreeHelper.GetChild(root, i))) yield return t;
        }
    }

    private static (Window Window, FakeTick Tick) ShowSysInfo(UiSession ui, IAppSettingsStore appStore)
    {
        var dialogs = new FakeDialogService();
        var (window, _) = ShowSettings(ui, appStore, dialogs, Pack("cs"));
        var tick = new FakeTick();
        ui.Invoke(() => { ((MainWindow)window).AttachInfo(Fixture(1, 1), tick); return 0; });
        UiNavigation.InvokeControl(ui, window, "Nav.SysInfo");
        ui.Invoke(() => { tick.Fire(); window.UpdateLayout(); return 0; });
        return (window, tick);
    }

    private static List<string> CardTexts(UiSession ui, Window window, string id) =>
        ui.Invoke(() => { window.UpdateLayout(); return Texts(DeviceViewTests.FindElement(window, id)!).ToList(); });

    private static void AssertRail(UiSession ui, Window window, string info, string settings, string sysInfo, string more, string created, string credits)
    {
        ui.Invoke(() =>
        {
            Assert.Equal(info, NameOf(window, "Nav.Info"));
            Assert.Equal(settings, NameOf(window, "Nav.Settings"));
            Assert.Equal(sysInfo, NameOf(window, "Nav.SysInfo"));
            Assert.Contains(settings, Texts(DeviceViewTests.FindElement(window, "Nav.Settings")!));
            Assert.Equal(credits, TextOf(window, "Rail.Credits"));
            Assert.Equal(created, TextOf(window, "Rail.Created"));
            var link = (System.Windows.Documents.Hyperlink)((RailView)Ancestor<RailView>(DeviceViewTests.FindElement(window, "Nav.Info")!)).FindName("MoreLink");
            Assert.Equal(more, ((System.Windows.Documents.Run)link.Inlines.FirstInline).Text);
            return 0;
        });
    }

    private static DependencyObject Ancestor<T>(DependencyObject d)
    {
        while (d is not T) d = VisualTreeHelper.GetParent(d) ?? throw new InvalidOperationException("no " + typeof(T).Name);
        return d;
    }

    [Fact]
    public void T8_Rail_navigation_and_credits_relabel_live()
    {
        using var ui = new UiSession();
        var adapter = NewAdapter(TempDir(), out _);
        var (window, _) = ShowSettings(ui, adapter, new FakeDialogService(), Pack("cs"));

        AssertRail(ui, window, "Informace", "Nastavení", "Systém", "Více", "Vytvořeno s pomocí AI Claude Code", "Architekt: Rikhaartti");
        adapter.Write("language", "en");
        AssertRail(ui, window, "Info", "Settings", "System", "More", "Created with AI Claude Code", "Architect: Rikhaartti");
        adapter.Write("language", "ja");
        AssertRail(ui, window, "情報", "設定", "システム", "詳細", "AI Claude Code で作成", "アーキテクト: Rikhaartti");
        adapter.Write("language", "cs");
        AssertRail(ui, window, "Informace", "Nastavení", "Systém", "Více", "Vytvořeno s pomocí AI Claude Code", "Architekt: Rikhaartti");
    }

    [Fact]
    public void T9_SysInfo_cards_relabel_live()
    {
        using var ui = new UiSession();
        var adapter = NewAdapter(TempDir(), out _);
        var (window, _) = ShowSysInfo(ui, adapter);

        void AssertCards(string storage, string load, string nav)
        {
            Assert.Contains(storage, CardTexts(ui, window, "SysInfo.Card.Storage"));
            Assert.Contains(load, CardTexts(ui, window, "SysInfo.Card.Cpu"));
            Assert.Equal(nav, ui.Invoke(() => AutomationProperties.GetName((SysInfoView)Ancestor<SysInfoView>(DeviceViewTests.FindElement(window, "SysInfo.Card.Cpu")!))));
        }

        AssertCards("ÚLOŽIŠTĚ", "ZATÍŽENÍ", "Systém");
        adapter.Write("language", "en");
        AssertCards("STORAGE", "LOAD", "System");
        adapter.Write("language", "ja");
        AssertCards("ストレージ", "負荷", "システム");
        adapter.Write("language", "cs");
        AssertCards("ÚLOŽIŠTĚ", "ZATÍŽENÍ", "Systém");
    }

    [Fact]
    public void T10_SysInfo_worker_thread_write_relabels_and_write_after_close_does_not_throw()
    {
        using var ui = new UiSession();
        var adapter = NewAdapter(TempDir(), out _);
        var (window, _) = ShowSysInfo(ui, adapter);

        Exception? fromWorker = null;
        var worker = new Thread(() =>
        {
            try { adapter.Write("language", "en"); }
            catch (Exception ex) { fromWorker = ex; }
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "worker write did not finish");
        Assert.Null(fromWorker);
        Assert.Contains("STORAGE", CardTexts(ui, window, "SysInfo.Card.Storage"));

        ui.Invoke(() => { window.Close(); return 0; });
        Assert.Null(Record.Exception(() => adapter.Write("language", "ja")));
    }

    private static EditorDocument NewEditorDocument() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new SystemEditorClock());

    private static EditorWindowOpener NewOpener(IAppSettingsStore appStore, string tag) =>
        new(() => null, _ => NewEditorDocument(), NewEditorDocument, new FakeDialogService(), Pack(tag))
        {
            BeforeShow = UiSession.PlaceOffscreen,
            SettingsStore = appStore,
        };

    private static EditorWindow OpenEditor(UiSession ui, EditorWindowOpener opener) =>
        ui.Invoke(() => { opener.OpenNew(); return opener.Windows[^1]; });

    private static (string Title, string Layers) EditorTexts(UiSession ui, EditorWindow editor) =>
        ui.Invoke(() => (editor.Title, ((TextBlock)editor.FindName("LayersLabel")).Text));

    // Runs with the static dialog translator restored and every opened editor force-closed.
    private static void WithEditors(Action<UiSession, SettingsStoreAdapter, EditorWindowOpener> test)
    {
        var previous = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            using var ui = new UiSession();
            var adapter = NewAdapter(TempDir(), out _);
            var opener = ui.Invoke(() => NewOpener(adapter, "cs"));
            try { test(ui, adapter, opener); }
            finally { ui.Invoke(() => { opener.CloseAll(); return 0; }); }
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previous;
        }
    }

    [Fact]
    public void T11_Open_editors_relabel_live() => WithEditors((ui, adapter, opener) =>
    {
        var editor = OpenEditor(ui, opener);
        Assert.Equal(("Editor motivů - Test", "Vrstvy"), EditorTexts(ui, editor));

        adapter.Write("language", "en");
        Assert.Equal(("Theme editor - Test", "Layers"), EditorTexts(ui, editor));

        var worker = new Thread(() => adapter.Write("language", "ja"));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "worker write did not finish");
        Assert.Equal(("テーマエディター - Test", "レイヤー"), EditorTexts(ui, editor));

        ui.Invoke(() => { editor.ForceClose(); return 0; });
        Assert.Null(Record.Exception(() => adapter.Write("language", "en")));
        Assert.Equal("テーマエディター - Test", ui.Invoke(() => editor.Title));
    });

    [Fact]
    public void T12_Editor_opened_after_switch_uses_new_language() => WithEditors((ui, adapter, opener) =>
    {
        adapter.Write("language", "en");
        Assert.Equal(("Theme editor - Test", "Layers"), EditorTexts(ui, OpenEditor(ui, opener)));
    });

    [Fact]
    public void T13_Editor_language_pick_changes_main_app_and_editor() => WithEditors((ui, adapter, opener) =>
    {
        var (window, _) = ShowSettings(ui, adapter, new FakeDialogService(), Pack("cs"));
        var picking = OpenEditor(ui, opener);

        ui.Invoke(() =>
        {
            typeof(EditorWindow).GetMethod("OnLanguagePicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(picking, new object[] { "ja" });
            return 0;
        });

        Assert.Equal("設定", ui.Invoke(() => HeaderText(window)));
        Assert.Equal("テーマエディター - Test", ui.Invoke(() => picking.Title));
        ui.Invoke(() => { window.Close(); return 0; });
    });

    [Fact]
    public void T14_Unsaved_editor_changes_survive_language_switch() => WithEditors((ui, adapter, opener) =>
    {
        var editor = OpenEditor(ui, opener);
        var document = ui.Invoke(() =>
        {
            editor.Document!.Execute(new PasteElementsCommand(new[] { new OpenImageElement { Id = "picture", Title = "Picture", Source = "missing.png", Width = 10, Height = 10 } }));
            return editor.Document;
        });

        adapter.Write("language", "en");

        ui.Invoke(() =>
        {
            Assert.Equal("Theme editor - Test", editor.Title);
            Assert.Same(document, editor.Document);
            Assert.Single(document.Elements);
            Assert.False(document.History.IsAtSavedPoint);
            return 0;
        });
    });

    private sealed class EmptyImportSource : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => throw new NotSupportedException();

        public void Apply(IReadOnlyList<SettingsImportRow> rows) => throw new NotSupportedException();
    }

    private static void Confirm(UiSession ui, WindowDialogService service) => ui.Invoke(() =>
    {
        service.ConfirmAsync(new ConfirmRequest("t1070", "dlg.confirm.forget.title", "dlg.btn.ok", DialogButton.Ok));
        return 0;
    });

    private static string ShownTitle<T>(UiSession ui, Action show) where T : Window => ui.Invoke(() =>
    {
        show();
        var window = System.Windows.Application.Current.Windows.OfType<T>().Single();
        var title = window.Title;
        window.Close();
        return title;
    });

    [Fact]
    public void T15_Dialog_opened_after_switch_uses_new_language()
    {
        using var ui = UiSession.OnApplicationThread();
        var adapter = NewAdapter(TempDir(), out _);
        var title = "";
        Action? whileOpen = null;
        var service = new WindowDialogService(Pack("cs"))
        {
            ShowOverride = d => { whileOpen?.Invoke(); title = d.Title; d.Close(); },
        };
        try
        {
            Confirm(ui, service);
            Assert.Equal("Zapomenout zařízení", title);

            // A switch while a dialog is open leaves that dialog unchanged.
            whileOpen = () => adapter.Write("language", "en");
            Confirm(ui, service);
            Assert.Equal("Zapomenout zařízení", title);

            whileOpen = null;
            Confirm(ui, service);
            Assert.Equal("Forget device", title);

            adapter.Write("language", "ja");
            Confirm(ui, service);
            Assert.Equal("デバイスの登録を解除", title);

            adapter.Write("language", "cs");
            Confirm(ui, service);
            Assert.Equal("Zapomenout zařízení", title);
        }
        finally
        {
            service.Detach();
        }
    }

    [Fact]
    public void T16_Windows_opened_after_switch_use_new_language()
    {
        using var ui = UiSession.OnApplicationThread();
        var adapter = NewAdapter(TempDir(), out _);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var import = new SettingsImportViewModel(new EmptyImportSource());
        var factory = new WindowFactory(Pack("cs"), weather, () => null);
        try
        {
            Assert.Equal("Počasí", ShownTitle<WeatherWindow>(ui, factory.ShowWeather));
            Assert.Equal("Importovat staré nastavení", ShownTitle<SettingsImportWindow>(ui, () => factory.ShowSettingsImport(import)));

            adapter.Write("language", "en");

            Assert.Equal("Weather", ShownTitle<WeatherWindow>(ui, factory.ShowWeather));
            Assert.Equal("Import old settings", ShownTitle<SettingsImportWindow>(ui, () => factory.ShowSettingsImport(import)));
        }
        finally
        {
            factory.Detach();
        }
    }

    [Fact]
    public void T17_Worker_thread_switch_reaches_next_dialog_and_detach_stops_following()
    {
        using var ui = UiSession.OnApplicationThread();
        var adapter = NewAdapter(TempDir(), out _);
        var title = "";
        var service = new WindowDialogService(Pack("cs")) { ShowOverride = d => { title = d.Title; d.Close(); } };
        try
        {
            var worker = new Thread(() => adapter.Write("language", "ja"));
            worker.Start();
            Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "worker write did not finish");
            Confirm(ui, service);
            Assert.Equal("デバイスの登録を解除", title);

            service.Detach();
            adapter.Write("language", "en");
            Confirm(ui, service);
            Assert.Equal("デバイスの登録を解除", title);
        }
        finally
        {
            service.Detach();
        }
    }

    private sealed class NoImportLibrary : IImportLibrary
    {
        public bool IsDuplicate(string path) => throw new NotSupportedException();
        public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy) => throw new NotSupportedException();
    }

    private sealed class NoImportPicker : IThemeFilePicker
    {
        public IReadOnlyList<string> PickImportFiles() => new List<string>();
        public ThemeExportTarget? PickExportTarget(string themeName) => throw new NotSupportedException();
        public string? PickImportFolder() => throw new NotSupportedException();
    }

    [Fact]
    public void T18_Import_window_opened_after_switch_uses_new_language_until_detach()
    {
        using var ui = UiSession.OnApplicationThread();
        var adapter = NewAdapter(TempDir(), out _);
        var opener = new ImportWindowOpener(Pack("cs"), new NoImportPicker(), new NoImportLibrary(), () => null);
        try
        {
            Assert.Equal("Import", ShownTitle<ImportWindow>(ui, opener.ShowImport));

            adapter.Write("language", "ja");
            Assert.Equal("インポート", ShownTitle<ImportWindow>(ui, opener.ShowImport));

            adapter.Write("language", "cs");
            Assert.Equal("Import", ShownTitle<ImportWindow>(ui, opener.ShowImport));

            opener.Detach();
            adapter.Write("language", "de");
            Assert.Equal("Import", ShownTitle<ImportWindow>(ui, opener.ShowImport));
        }
        finally
        {
            opener.Detach();
        }
    }

    private static WeatherWindow ShowWeatherWindow(UiSession ui)
    {
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        return (WeatherWindow)ui.ShowOffscreen(() => new WeatherWindow(vm, Pack("cs")));
    }

    private static T Named<T>(Window window, string name) => (T)window.FindName(name);

    private static void AssertWeatherLabels(UiSession ui, WeatherWindow window, string tag) => ui.Invoke(() =>
    {
        var loc = Pack(tag);
        Assert.Equal(loc.Get("wx.title"), window.Title);
        Assert.Equal(loc.Get("wx.title"), Named<TextBlock>(window, "TitleText").Text);
        Assert.Equal(loc.Get("wx.key.label"), Named<TextBlock>(window, "KeyLabel").Text);
        Assert.Equal(loc.Get("wx.refresh.every"), Named<TextBlock>(window, "RefreshEveryLabel").Text);
        foreach (var (name, key) in new[]
        {
            ("RevealCheck", "wx.key.reveal.btn"), ("TestButton", "wx.key.test.btn"), ("KeyLink", "wx.key.link"),
            ("ClearButton", "wx.key.clear.btn"), ("RefreshButton", "wx.refresh.btn"), ("SaveButton", "wx.save.btn"),
            ("CancelButton", "common.cancel.btn"),
        })
        {
            var button = Named<ContentControl>(window, name);
            Assert.Equal(loc.Get(key), button.Content);
            Assert.Equal(loc.Get(key), AutomationProperties.GetName(button));
        }

        Assert.Equal(loc.Get("wx.key.label"), AutomationProperties.GetName(Named<DependencyObject>(window, "KeyBox")));
        Assert.Equal(loc.Get("wx.refresh.every"), AutomationProperties.GetName(Named<DependencyObject>(window, "RefreshEveryBox")));
        Assert.Equal(loc.Get("wx.state.no-key"), Named<TextBlock>(window, "StatusText").Text);
        Assert.Contains(Descendants(window).OfType<System.Windows.Controls.Button>(), b => AutomationProperties.GetName(b) == loc.Get("common.close.btn"));
        return 0;
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    [Fact]
    public void T18_Open_weather_window_relabels_live_and_keeps_unsaved_input()
    {
        using var ui = new UiSession();
        var adapter = NewAdapter(TempDir(), out _);
        var window = ShowWeatherWindow(ui);
        AssertWeatherLabels(ui, window, "cs");
        ui.Invoke(() =>
        {
            Named<PasswordBox>(window, "KeyBox").Password = "typed-key";
            Named<System.Windows.Controls.CheckBox>(window, "RevealCheck").IsChecked = true;
            Named<System.Windows.Controls.ComboBox>(window, "RefreshEveryBox").SelectedItem = 120;
            return 0;
        });

        foreach (var tag in new[] { "en", "ja" })
        {
            adapter.Write("language", tag);
            AssertWeatherLabels(ui, window, tag);
        }

        ui.Invoke(() =>
        {
            Assert.Equal("typed-key", Named<PasswordBox>(window, "KeyBox").Password);
            Assert.Equal("typed-key", Named<TextBlock>(window, "KeyPeek").Text);
            Assert.Equal(120, Named<System.Windows.Controls.ComboBox>(window, "RefreshEveryBox").SelectedItem);
            window.Close();
            return 0;
        });
    }

    [Fact]
    public void T19_Weather_window_follows_worker_thread_and_stops_after_close()
    {
        using var ui = new UiSession();
        var adapter = NewAdapter(TempDir(), out _);
        var window = ShowWeatherWindow(ui);

        var worker = new Thread(() => adapter.Write("language", "en"));
        worker.Start();
        while (!worker.Join(TimeSpan.FromMilliseconds(10))) ui.Invoke(() => 0);
        AssertWeatherLabels(ui, window, "en");

        ui.Invoke(() => { window.Close(); return 0; });
        adapter.Write("language", "ja");
        Assert.Equal("Weather", ui.Invoke(() => window.Title));
    }

    // Base telemetry shared by all fixtures; disks and adapters are injected by Fixture().
    private static FakeSysInfoSource Fixture(int disks, int adapters)
    {
        var s = new FakeSysInfoSource();
        s.Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
        s.Set("cpu.model", "Ryzen 9 9950X");
        s.Set("cpu.load", 3);
        s.Set("cpu.clock", 4136);
        s.Set("cpu.temp", 47);

        s.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        s.Set("gpu.load", 0);
        s.Set("gpu.clock", 2595);
        s.Set("gpu.temp", 31);
        s.Set("gpu.power", 58);
        s.Set("gpu.mem.used", 2048);
        s.Set("gpu.mem.free", 6144);

        s.Set("ram.total.gb", 16);
        s.Set("ram.used.gb", 24.8);
        s.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

        s.Set("cpu.fan", 1180);
        s.Set("gpu.fan", 1100);
        s.Set("fan.cpuopt", 1250);
        s.Set("fan.pump", 2650);
        s.Set("fan.case1", 820);
        s.Set("fan.case2", 815);

        for (int i = 0; i < disks; i++)
        {
            var letter = ((char)('C' + i)).ToString();
            s.Drives.Add(letter);
            s.Set("disk.info", $"Test SSD {letter} 1TB|NVMe|1000204886016|{i + 1}", letter);
            s.Set("disk.temp", 35 + i, (i + 1).ToString());
            s.Set("disk.volume.used", 40 + i, letter);
        }

        var names = Enumerable.Range(1, adapters).Select(n => $"Adapter {n}").ToArray();
        s.Set("net.adapters", string.Join("\n", names.Select(n => $"{n}|Ethernet|2500000000")));
        for (int i = 0; i < names.Length; i++)
        {
            s.Set("net.down", 100 + i * 10, names[i]);
            s.Set("net.up", 10 + i, names[i]);
        }
        return s;
    }

    private sealed class FakeSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    [Fact]
    public void T20_Language_switch_refetches_weather_with_new_lang()
    {
        using var ui = new UiSession();
        using var rig = new WeatherRig(ui);

        rig.Adapter.Write("language", "en");
        rig.AssertRequest(1, "lang=en");

        rig.Clock.Advance(10_000);
        rig.Adapter.Write("language", "ja");
        rig.AssertRequest(2, "lang=ja");
    }

    [Fact]
    public void T21_Weather_refetch_is_debounced_and_stops_after_close()
    {
        using var ui = new UiSession();
        using var rig = new WeatherRig(ui);

        rig.Adapter.Write("language", "en");
        rig.AssertRequest(1, "lang=en");
        rig.Adapter.Write("language", "ja"); // T1074: second switch within 10 s must refetch, not be debounced
        rig.AssertRequest(2, "lang=ja");

        rig.Close();
        rig.Clock.Advance(10_000);
        rig.Adapter.Write("language", "cs");
        Thread.Sleep(500);
        Assert.Equal(2, rig.Http.Calls);
    }

    // Host composed through its real Create() (window never shown) around a WeatherService with a live language source.
    private sealed class WeatherRig : IDisposable
    {
        private readonly UiSession _ui;
        private Window? _window;

        public SettingsStoreAdapter Adapter { get; }
        public WeatherClock Clock { get; } = new();
        public CaptureHandler Http { get; } = new();

        public WeatherRig(UiSession ui)
        {
            _ui = ui;
            var dir = TempDir();
            Adapter = NewAdapter(dir, out _);
            Adapter.Write("language", "cs");
            var settings = new OpenTurzx.Core.Weather.WeatherSettings(
                "0123456789abcdef0123456789abcdef", "metric", 30, "auto", "short", 50.08, 14.42, "Prague CZ");
            var service = new OpenTurzx.Core.Weather.WeatherService(settings, Http, Clock, new SilentWeatherLog())
            {
                Demand = true,
                LanguageSource = new UiLanguage(dir).Tag,
            };
            var host = new MainWindowHost(dir, "cs", noActivate: true, weatherService: service);
            var create = typeof(MainWindowHost).GetMethod("Create",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            _window = OnAppThread(() => (Window)create.Invoke(host, null)!);
        }

        public void AssertRequest(int call, string lang)
        {
            Assert.True(SpinWait.SpinUntil(() => Http.Calls >= call, TimeSpan.FromSeconds(5)), $"no weather request #{call}");
            Assert.Equal(call, Http.Calls);
            Assert.Contains(lang, Http.LastUri);
        }

        // MainWindow cancels Closing and hides, so Window.Close() never raises Closed; raise it directly, once.
        public void Close() => OnAppThread(() =>
        {
            if (_window is not { } window) return 0;
            _window = null;
            typeof(Window).GetMethod("OnClosed",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, new object[] { EventArgs.Empty });
            return 0;
        });

        // Create() hooks Application events, so it must run on the thread that owns the shared Application (as in production).
        private T OnAppThread<T>(Func<T> action) =>
            System.Windows.Application.Current is { } app ? app.Dispatcher.Invoke(action) : _ui.Invoke(action);

        public void Dispose() => Close();
    }

    private sealed class WeatherClock : OpenTurzx.Core.Telemetry.ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class SilentWeatherLog : OpenTurzx.Core.Weather.IWeatherLog
    {
        public void Write(string line) { }
    }

    private sealed class CaptureHandler : System.Net.Http.HttpMessageHandler
    {
        private volatile int _calls;
        public int Calls => _calls;
        public string LastUri { get; private set; } = "";

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri!.ToString();
            _calls++;
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }
}
