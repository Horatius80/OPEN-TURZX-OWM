// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T511 (S50 HARNESS): shared in-process E2E kit. Off-screen EditorWindow driven via AutomationPeers
// (Invoke/Value/Toggle/SelectionItem) + RenderTargetBitmap PNG. No OS input, no focus, no screen copy.
// All methods must be called from the test thread; they marshal onto the UiSession dispatcher themselves.
internal static class EditorE2EKit
{
    private sealed class KitClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Fresh per-test temp dir (caller deletes via Directory.Delete in finally).</summary>
    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Evidence dir for a scenario: env OPENTURZX_E2E_DIR when non-empty, else &lt;repoRoot&gt;/work/e2e (git-ignored). Created idempotently.</summary>
    public static string EvidenceDir(string scenarioId)
    {
        var env = Environment.GetEnvironmentVariable("OPENTURZX_E2E_DIR");
        string root = string.IsNullOrWhiteSpace(env) ? Path.Combine(FindRepoRoot(), "work", "e2e") : env;
        string d = Path.Combine(root, scenarioId);
        Directory.CreateDirectory(d);
        return d;
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git"))
                || File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
                return dir.FullName;
        }
        return AppContext.BaseDirectory;
    }

    /// <summary>Opens an off-screen EditorWindow for doc (null = 320x240 blank). Returns the window and its opener.</summary>
    public static (EditorWindow Window, EditorWindowOpener Opener) OpenEditor(UiSession ui, EditorDocument? doc = null)
    {
        var d = doc ?? new EditorDocument(new OpenThemeDocument { Name = "E2E", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new KitClock());
        var opener = new EditorWindowOpener(() => null, _ => d, () => d, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("E2E"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Last();
        ui.Invoke(() => { w.Left = StudioTestHost.OffscreenCoord; w.Top = StudioTestHost.OffscreenCoord; return true; });
        return (w, opener);
    }

    public static FrameworkElement? FindById(Window w, string automationId) => FindIn(w, automationId);

    /// <summary>Number of element rows in the layer list; the layer group headers are not element rows.</summary>
    public static int ElementRowCount(Window w)
    {
        var list = FindById(w, "Edt.Layers") as ItemsControl ?? throw new InvalidOperationException("Edt.Layers");
        return list.Items.OfType<ListBoxItem>()
            .Count(i => AutomationProperties.GetAutomationId(i) is var id && id.StartsWith("Edt.Layers.", StringComparison.Ordinal) && int.TryParse(id["Edt.Layers.".Length..], out _));
    }

    /// <summary>T1085: the translated element kind, as the layer row shows it.</summary>
    public static string KindName(UiSession ui, EditorWindow w, string kind) => ui.Invoke(() =>
    {
        // A reopened window relabels in its queued Loaded pass; let it run before reading.
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var text = w.Loc!.Get("edt.kind." + kind);
        Assert.NotEqual("[!edt.kind." + kind + "]", text);
        return text;
    });

    private static FrameworkElement? FindIn(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
            if (FindIn(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static FrameworkElement Need(UiSession ui, Window w, string id) =>
        ui.Invoke(() => FindById(w, id)) ?? throw new InvalidOperationException($"AutomationId '{id}' not found.");

    private static T Pattern<T>(FrameworkElement el, PatternInterface p) where T : class =>
        (UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(p) as T)
        ?? throw new InvalidOperationException($"{el.GetType().Name} lacks {p}.");

    /// <summary>Invokes the peer action, then drains ApplicationIdle so command CanExecute/enable state is fresh before the caller reads it.</summary>
    public static void Invoke(UiSession ui, Window w, string id) =>
        ui.Invoke(() =>
        {
            Pattern<IInvokeProvider>(Need(ui, w, id), PatternInterface.Invoke).Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

    /// <summary>Sets a text value through the ValueProvider (TextBox) and commits by LostFocus-free path: Value pattern setter.</summary>
    public static void SetValue(UiSession ui, Window w, string id, string value) =>
        ui.Invoke(() =>
        {
            var el = Need(ui, w, id);
            Pattern<IValueProvider>(el, PatternInterface.Value).SetValue(value);
            if (el is TextBox tb) tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource(); // commit without focus
            return true;
        });

    public static void Toggle(UiSession ui, Window w, string id) =>
        ui.Invoke(() => { Pattern<IToggleProvider>(Need(ui, w, id), PatternInterface.Toggle).Toggle(); return true; });

    public static void SelectItem(UiSession ui, Window w, string id) =>
        ui.Invoke(() => { Pattern<ISelectionItemProvider>(Need(ui, w, id), PatternInterface.SelectionItem).Select(); return true; });

    public static string CapturePng(UiSession ui, FrameworkElement element, string path) =>
        ui.Invoke(() =>
        {
            int pw = (int)Math.Ceiling(element.ActualWidth), ph = (int)Math.Ceiling(element.ActualHeight);
            Assert.True(pw > 0 && ph > 0, $"zero-size render {pw}x{ph}");
            var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(element);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            enc.Save(fs);
            return path;
        });

    /// <summary>Whole EditorWindow content (toolbar + panels + canvas) as PNG; same encoder path as CapturePng.</summary>
    public static string CaptureWindowPng(UiSession ui, Window window, string path) =>
        ui.Invoke(() =>
        {
            var content = window.Content as FrameworkElement ?? throw new InvalidOperationException("Window has no FrameworkElement content.");
            int pw = (int)Math.Ceiling(content.ActualWidth), ph = (int)Math.Ceiling(content.ActualHeight);
            Assert.True(pw > 0 && ph > 0, $"zero-size window render {pw}x{ph}");
            var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(content);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            enc.Save(fs);
            return path;
        });

    public static EditorViewModel Vm(Window w) =>
        (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;

    /// <summary>Save As through the real File.SaveAs menu command; the SaveFileDialog is replaced by EditorWindow.SavePathOverride.</summary>
    public static void SaveTo(UiSession ui, Window w, string path)
    {
        ui.Invoke(() =>
        {
            ((EditorWindow)w).SavePathOverride = () => path;
            Vm(w).MenuCommands["File.SaveAs"]!.Execute(null);
            return true;
        });
        Assert.True(File.Exists(path), "File.SaveAs did not write " + path);
    }

    /// <summary>Loads the saved file into a fresh EditorWindow; returns the window and the loaded document.</summary>
    public static (EditorWindow Window, EditorDocument Doc) ReopenAndLoad(UiSession ui, string path)
    {
        OpenThemeDocument model;
        using (var fs = File.OpenRead(path)) model = OpenThemeLoader.Load(fs);
        var doc = new EditorDocument(model, new KitClock());
        var (w, _) = OpenEditor(ui, doc);
        return (w, doc);
    }

    public static void CloseAll(UiSession ui, EditorWindowOpener? opener, params Window?[] extra) =>
        ui.Invoke(() =>
        {
            foreach (var x in (opener?.Windows.ToList() ?? new()).Cast<Window>().Concat(extra.Where(e => e is not null).Cast<Window>()).Distinct())
                x.Close();
            return true;
        });
}
