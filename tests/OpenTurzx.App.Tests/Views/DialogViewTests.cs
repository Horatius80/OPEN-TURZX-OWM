// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 7.x shared dialogs (Dlg.Confirm, Dlg.Error) on the tier-1 STA harness.
// Dialogs are shown non-modal and off-screen (never ShowDialog). No input emulation, no screen capture.
[Collection("Views")]
public class DialogViewTests
{
    private const string TitleKey = "dlg.confirm.wxkey.title";
    private const string MessageKey = "dlg.confirm.wxkey.msg";

    [Fact]
    public void Confirm_HasIdTitleMessageAndOkCancelButtons()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, MessageKey, DialogButton.Cancel), loc);

        var nodes = Walk(ui, window);
        Assert.NotEmpty(nodes);
        Assert.Contains(nodes, n => n.AutomationId == "Dlg.Confirm");

        var title = ui.Invoke(() => window.Title);
        Assert.False(string.IsNullOrWhiteSpace(title), "Dlg.Confirm window must have a non-empty title (A25).");

        var message = loc.Get(MessageKey);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.Contains(nodes, n => n.Name == message);

        var ok = FindNode(nodes, "Dlg.Confirm.Ok");
        var cancel = FindNode(nodes, "Dlg.Confirm.Cancel");
        Assert.False(string.IsNullOrWhiteSpace(ok?.Name), "Dlg.Confirm.Ok must exist with a non-empty Name.");
        Assert.False(string.IsNullOrWhiteSpace(cancel?.Name), "Dlg.Confirm.Cancel must exist with a non-empty Name.");
    }

    [Fact]
    public void Confirm_CancelDefault_CancelIsDefaultAndCancel_OkIsNot()
    {
        using var ui = new UiSession();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, MessageKey, DialogButton.Cancel), CreateLocalization());

        var state = ui.Invoke(() =>
        {
            var ok = FindVisual(window, "Dlg.Confirm.Ok") as Button;
            var cancel = FindVisual(window, "Dlg.Confirm.Cancel") as Button;
            return (
                OkFound: ok is not null,
                CancelFound: cancel is not null,
                OkIsDefault: ok?.IsDefault ?? false,
                CancelIsDefault: cancel?.IsDefault ?? false,
                CancelIsCancel: cancel?.IsCancel ?? false);
        });
        Assert.True(state.OkFound, "Dlg.Confirm.Ok must exist in the dialog visual tree.");
        Assert.True(state.CancelFound, "Dlg.Confirm.Cancel must exist in the dialog visual tree.");
        Assert.True(state.CancelIsDefault, "Cancel must be the default button for DefaultButton=Cancel (A11).");
        Assert.True(state.CancelIsCancel, "Cancel must be the cancel button so Esc closes the dialog (A15).");
        Assert.False(state.OkIsDefault, "Ok must not be the default button when DefaultButton=Cancel.");
    }

    [Fact]
    public void Confirm_InvokeCancel_SetsResultCancelAndClosesWindow()
    {
        using var ui = new UiSession();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, MessageKey, DialogButton.Cancel), CreateLocalization());

        InvokeById(ui, window, "Dlg.Confirm.Cancel");
        FlushUi(ui, window);

        var dialog = (DialogWindow)window;
        Assert.Equal(DialogButton.Cancel, ui.Invoke(() => dialog.Result));
        Assert.False(ui.Invoke(() => window.IsVisible), "Dlg.Confirm must close after Cancel is invoked.");
    }

    [Fact]
    public void Error_HasCopyDetailsButton_AndNoStackTraceText()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, new ConfirmRequest("Dlg.Error", TitleKey, MessageKey, DialogButton.Ok), loc);

        var nodes = Walk(ui, window);
        Assert.NotEmpty(nodes);
        Assert.Contains(nodes, n => n.AutomationId == "Dlg.Error");
        Assert.Contains(nodes, n => n.AutomationId == "Dlg.Error.Copy" && !string.IsNullOrWhiteSpace(n.Name));

        var message = loc.Get(MessageKey);
        Assert.Contains(nodes, n => n.Name == message);
        Assert.DoesNotContain(nodes, n => n.Name.Contains("   at ", StringComparison.Ordinal));
    }

    [Fact]
    public void AllDialogs_IdsRegisteredAndInteractiveElementsNamed()
    {
        var registered = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(registered);

        var requests = new[]
        {
            new ConfirmRequest("Dlg.Confirm", TitleKey, MessageKey, DialogButton.Cancel),
            new ConfirmRequest("Dlg.Error", TitleKey, MessageKey, DialogButton.Ok),
        };

        using var ui = new UiSession();
        var loc = CreateLocalization();
        foreach (var request in requests)
        {
            var window = Show(ui, request, loc);
            var nodes = Walk(ui, window);

            var dialogIds = nodes
                .Select(n => n.AutomationId)
                .Where(id => id.StartsWith("Dlg.", StringComparison.Ordinal))
                .ToList();
            Assert.Contains(request.DialogId, dialogIds);

            var unregistered = dialogIds.Where(id => !registered.Contains(id)).ToList();
            Assert.Empty(unregistered);

            // Interactive elements are the dotted sub-ids (Dlg.X.Y); each must expose a non-empty Name (A25).
            var interactive = nodes
                .Where(n => n.AutomationId.StartsWith("Dlg.", StringComparison.Ordinal)
                            && n.AutomationId.Count(c => c == '.') >= 2)
                .ToList();
            Assert.NotEmpty(interactive);
            var unnamed = interactive.Where(n => string.IsNullOrWhiteSpace(n.Name)).ToList();
            Assert.Empty(unnamed);
        }
    }

    // Characterisation: "key:N" renders the cs text with {count}=N; an unknown key stays visible as [!key].
    [Fact]
    public void Confirm_KeyWithCount_RendersCountAndUnknownKeyStaysVisible()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var expected = loc.Get("dev.sub.delete.msg", 1).Replace("{count}", "1");
        Assert.False(string.IsNullOrEmpty(expected));
        Assert.DoesNotContain("[!", expected);
        Assert.DoesNotContain("{count}", expected);

        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, "dev.sub.delete.msg:1", DialogButton.Cancel), loc);
        var nodes = Walk(ui, window);
        Assert.Contains(nodes, n => n.Name == expected);

        var unknown = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, "dev.sub.nope.msg:1", DialogButton.Cancel), loc);
        var unknownNodes = Walk(ui, unknown);
        Assert.Contains(unknownNodes, n => n.Name == "[!dev.sub.nope.msg]");
    }

    [Fact]
    public void T14d2_YesNoLabelKeys_ButtonsShowYesNo()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var ctor = typeof(ConfirmRequest).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        Assert.True(ctor.GetParameters().Length >= 6, "ConfirmRequest needs OkLabelKey/CancelLabelKey params.");
        Assert.NotNull(typeof(ConfirmRequest).GetProperty("OkLabelKey"));
        Assert.NotNull(typeof(ConfirmRequest).GetProperty("CancelLabelKey"));
        var req = (ConfirmRequest)ctor.Invoke(new object?[] { "Dlg.Confirm", TitleKey, MessageKey, DialogButton.Ok, "dlg.btn.yes", "dlg.btn.no" });
        var window = Show(ui, req, loc);

        var nodes = Walk(ui, window);
        Assert.Equal(loc.Get("dlg.btn.yes"), FindNode(nodes, "Dlg.Confirm.Ok")?.Name);
        Assert.Equal(loc.Get("dlg.btn.no"), FindNode(nodes, "Dlg.Confirm.Cancel")?.Name);
    }

    [Fact]
    public void T14d2_NoLabelKeys_ButtonsKeepOkCancel()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, MessageKey, DialogButton.Cancel), loc);

        var nodes = Walk(ui, window);
        Assert.Equal(loc.Get("dlg.btn.ok"), FindNode(nodes, "Dlg.Confirm.Ok")?.Name);
        Assert.Equal(loc.Get("dlg.btn.cancel"), FindNode(nodes, "Dlg.Confirm.Cancel")?.Name);
    }

    // T1017 (user decision 2026-12-26, approved overview-1/2.png): delete confirm shows E74D (Delete) in
    // Font.SystemIcons and the Ok label of dev.sub.delete ("Delete"); clear/restart keep F86A in IconFont.
    [Fact]
    public void T1017_ConfirmDelete_RailShowsDeleteGlyphAndDeleteLabel()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", "dev.sub.delete.title", "dev.sub.delete.msg:1", DialogButton.Cancel, "dev.sub.delete"), loc);

        Assert.True(ui.Invoke(() => HasRailGlyph(window!, "\uE74D")), "Rail glyph E74D expected.");
        Assert.True(ui.Invoke(() => RailGlyphUsesFont(window!, "Font.SystemIcons")), "Rail glyph must use Font.SystemIcons.");
        var okContent = ui.Invoke(() => (FindVisual((DependencyObject)window.Content!, "Dlg.Confirm.Ok") as Button)?.Content as string);
        Assert.NotNull(okContent);
        Assert.Equal(loc.Get("dev.sub.delete"), okContent);
        var cancelDefault = ui.Invoke(() => (FindVisual((DependencyObject)window.Content!, "Dlg.Confirm.Cancel") as Button)?.IsDefault ?? false);
        Assert.True(cancelDefault, "Cancel stays the default button.");
    }

    [Theory]
    [InlineData("dev.sub.clear.title")]
    [InlineData("dev.sub.restart.title")]
    public void T1017_ClearAndRestart_KeepInfoGlyphAndOkLabel(string titleKey)
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", titleKey, MessageKey, DialogButton.Cancel), loc);

        Assert.True(ui.Invoke(() => HasRailGlyph(window!, "\uF86A")), "Rail glyph F86A expected for " + titleKey + ".");
        Assert.True(ui.Invoke(() => RailGlyphUsesFont(window!, "IconFont")), "Rail glyph must stay in IconFont for " + titleKey + ".");
        var okContent = ui.Invoke(() => (FindVisual((DependencyObject)window.Content!, "Dlg.Confirm.Ok") as Button)?.Content as string);
        Assert.NotNull(okContent);
        Assert.Equal(loc.Get("dlg.btn.ok"), okContent);
    }

    // T1017 visual evidence: delete confirm PNG (light + dark) for the rail-icon check.
    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light, "light")]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark, "dark")]
    public void T1017_Renders_DeleteConfirm_Png(OpenTurzx.App.Shell.ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(FindRepoLangDir(), "..", "work", "t1017");
        Directory.CreateDirectory(dir);
        using var ui = new UiSession();
        var w = Show(ui, new ConfirmRequest("Dlg.Confirm", "dev.sub.delete.title", "dev.sub.delete.msg:1", DialogButton.Cancel, "dev.sub.delete"), CreateLocalization());
        ui.Invoke(() =>
        {
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, w.Resources);
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(dir, $"dialog-delete-{name}.png"));
            png.Save(stream);
            return true;
        });
        Assert.True(new FileInfo(Path.Combine(dir, $"dialog-delete-{name}.png")).Length > 1000);
    }

    private static bool HasRailGlyph(Window window, string glyph) =>
        Descendants<System.Windows.Controls.TextBlock>(window).Any(t => t.Text == glyph);

    private static bool RailGlyphUsesFont(Window window, string fontKey) =>
        Descendants<System.Windows.Controls.TextBlock>(window)
            .Where(t => t.Text is "\uE74D" or "\uF86A")
            .Any(t => Equals(t.FontFamily, window.FindResource(fontKey)));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var x in Descendants<T>(child)) yield return x;
        }
    }

    private static Window Show(UiSession ui, ConfirmRequest request, LocalizationService loc) =>
        ui.ShowOffscreen(() => DialogWindow.Create(request, loc));

    // T1018 (user decision 2026-12-26): the counted delete text is grammatically right in every language.
    [Theory]
    [InlineData("cs", 1, "Smazat 1 soubor ze zařízení?")]
    [InlineData("cs", 2, "Smazat 2 soubory ze zařízení?")]
    [InlineData("cs", 4, "Smazat 4 soubory ze zařízení?")]
    [InlineData("cs", 5, "Smazat 5 souborů ze zařízení?")]
    [InlineData("cs", 22, "Smazat 22 souborů ze zařízení?")]
    [InlineData("sk", 1, "Odstrániť 1 súbor zo zariadenia?")]
    [InlineData("sk", 2, "Odstrániť 2 súbory zo zariadenia?")]
    [InlineData("sk", 4, "Odstrániť 4 súbory zo zariadenia?")]
    [InlineData("sk", 5, "Odstrániť 5 súborov zo zariadenia?")]
    [InlineData("sk", 22, "Odstrániť 22 súborov zo zariadenia?")]
    [InlineData("en", 1, "Delete 1 file from the device?")]
    [InlineData("en", 5, "Delete 5 files from the device?")]
    [InlineData("de", 1, "1 Datei vom Gerät löschen?")]
    [InlineData("de", 5, "5 Dateien vom Gerät löschen?")]
    [InlineData("fr", 1, "Supprimer 1 fichier de l'appareil ?")]
    [InlineData("fr", 5, "Supprimer 5 fichiers de l'appareil ?")]
    [InlineData("hu", 1, "1 fájl törlése az eszközről?")]
    [InlineData("hu", 5, "5 fájl törlése az eszközről?")]
    [InlineData("ja", 1, "デバイスから 1 個のファイルを削除しますか?")]
    [InlineData("ja", 5, "デバイスから 5 個のファイルを削除しますか?")]
    [InlineData("ko", 1, "기기에서 파일 1개를 삭제하시겠습니까?")]
    [InlineData("ko", 5, "기기에서 파일 5개를 삭제하시겠습니까?")]
    [InlineData("zh-Hans", 1, "要从设备删除 1 个文件吗?")]
    [InlineData("zh-Hans", 5, "要从设备删除 5 个文件吗?")]
    [InlineData("zh-Hant", 1, "要從裝置刪除 1 個檔案嗎?")]
    [InlineData("zh-Hant", 5, "要從裝置刪除 5 個檔案嗎?")]
    public void T1018_ConfirmDelete_UsesPluralFormOfTheCount(string tag, int count, string expected)
    {
        using var ui = new UiSession();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = tag });
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", "dev.sub.delete.title", $"dev.sub.delete.msg:{count}", DialogButton.Cancel, "dev.sub.delete"), loc);

        Assert.Contains(Walk(ui, window), n => n.Name == expected);
    }

    // T1018: a subject that is not counted is a name, also when it consists of digits.
    [Fact]
    public void T1018_ConfirmImport_NumericNameFillsName()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var expected = loc.Get("dlg.confirm.import.msg").Replace("{name}", "2024");
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", TitleKey, "dlg.confirm.import.msg:2024", DialogButton.Cancel), loc);

        Assert.Contains("2024", expected);
        Assert.Contains(Walk(ui, window), n => n.Name == expected);
    }

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = "en" });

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

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static UiNode? FindNode(IReadOnlyList<UiNode> nodes, string id) =>
        nodes.FirstOrDefault(n => n.AutomationId == id);

    private static IReadOnlyList<UiNode> Walk(UiSession ui, Window window) =>
        ui.Invoke(() => UiTree.Walk(window));

    private static DependencyObject? FindVisual(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id)
        {
            return root;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var hit = FindVisual(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    private static void InvokeById(UiSession ui, Window window, string id) =>
        ui.Invoke(() =>
        {
            var element = FindVisual(window, id) as UIElement;
            Assert.True(element is not null, $"{id} must exist in the dialog visual tree.");
            var invoke = UIElementAutomationPeer.CreatePeerForElement(element!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.True(invoke is not null, $"{id} must expose the UIA Invoke pattern (S09 R1).");
            invoke!.Invoke();
            return true;
        });

    [Theory]
    [InlineData("Dlg.EditorUnsaved.Apply", EditorUnsavedChoice.Apply)]
    [InlineData("Dlg.EditorUnsaved.Save", EditorUnsavedChoice.Save)]
    [InlineData("Dlg.EditorUnsaved.Discard", EditorUnsavedChoice.Discard)]
    [InlineData("Dlg.EditorUnsaved.Stay", EditorUnsavedChoice.Stay)]
    public void T1131_EditorUnsaved_FourChoices_ReturnExpectedChoice(string buttonId, EditorUnsavedChoice expected)
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var dlg = (DialogWindow)ui.ShowOffscreen(() => DialogWindow.CreateEditorUnsaved(loc, "MyTheme", OpenTurzx.App.Shell.ThemeMode.Light));
        ui.Invoke(() =>
        {
            Assert.Equal("Dlg.EditorUnsaved", AutomationProperties.GetAutomationId(dlg));
            Assert.Equal(EditorUnsavedChoice.Stay, dlg.UnsavedChoice);
            return true;
        });
        InvokeById(ui, dlg, buttonId);
        FlushUi(ui, dlg);
        Assert.Equal(expected, ui.Invoke(() => ((DialogWindow)dlg).UnsavedChoice));
    }

    private static void FlushUi(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
}
