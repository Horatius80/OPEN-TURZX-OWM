// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T070 RED (T063 slice C1): Editor File>New keeps the name entered in NewThemeDialog.
// Expected API: EditorWindow.NewRequested becomes Action<string name,int w,int h,string bg,string msg>; EditorWindowOpener
// forwards the name so the replacement window's Document.Model.Name == entered name (like OpenNew(name,w,h,bg)).
[Collection("Views")]
public class T070EditorFileNewNameTests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero); }
    private static EditorDocument Doc() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private sealed class Rig : IDisposable
    {
        public UiSession Ui = new();
        public EditorWindowOpener Opener = null!;
        public EditorWindow Old = null!;
        public EditorDocument OldDoc = null!;
        public Rig(bool ok)
        {
            Opener = new EditorWindowOpener(() => null, _ => Doc(), () => Doc(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() =>
            {
                Opener.OpenTheme("Alpha");
                Old = Opener.Windows[0];
                OldDoc = Old.Document!;
                Old.UnsavedChoiceOverride = () => 2;
                Old.NewDialogFactory = () =>
                {
                    NewThemeDialog.DeviceW = 1920; NewThemeDialog.DeviceH = 480;
                    var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
                    d.Loaded += (_, _) =>
                    {
                        ((TextBox)d.FindName("NameBox")).Text = "My Theme";
                        var b = (Button)d.FindName(ok ? "OkBtn" : "CancelBtn");
                        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(b).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();   // like RunNew
                    };
                    return d;
                };
                return true;
            });
        }
        public void FileNew() => Ui.Invoke(() => { ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer((Button)Find(Old, "Edt.New")!).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke(); return true; });
        public EditorWindow? Replacement() => Ui.Invoke(() => Opener.Windows.Count == 1 && !ReferenceEquals(Opener.Windows[0], Old) ? Opener.Windows[0] : null);
        public void Dispose() { Ui.Invoke(() => { Opener.CloseAll(); return true; }); Ui.Dispose(); }
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && System.Windows.Automation.AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    private static EditorWindow WaitReplacement(Rig r)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        EditorWindow? w = null;
        while (DateTime.UtcNow < end && (w = r.Replacement()) is null) Thread.Sleep(50);
        Assert.True(w is not null, "File>New must replace the editor window");
        return w!;
    }

    [Fact]
    public void FileNew_EnteredName_BecomesThemeName()
    {
        using var r = new Rig(true);
        r.FileNew();
        var w = WaitReplacement(r);
        Assert.Equal("My Theme", r.Ui.Invoke(() => w.Document!.Model.Name));
    }

    [Fact]
    public void FileNew_KeepsSizeAndBackground()
    {
        using var r = new Rig(true);
        r.FileNew();
        var w = WaitReplacement(r);
        var (cw, ch, bg) = r.Ui.Invoke(() => (w.Document!.Model.Canvas.Width, w.Document.Model.Canvas.Height, w.Document.Model.Background));
        Assert.Equal((1920, 480, "#FF202020"), (cw, ch, bg));
        Assert.Equal("My Theme", r.Ui.Invoke(() => w.Document!.Model.Name));
    }

    [Fact]
    public void FileNew_Cancel_KeepsCurrentDocument()
    {
        using var r = new Rig(false);
        r.FileNew();
        Thread.Sleep(800);
        var (count, same, name) = r.Ui.Invoke(() => (r.Opener.Windows.Count, ReferenceEquals(r.Opener.Windows[0], r.Old), r.Old.Document!.Model.Name));
        Assert.Equal(1, count);
        Assert.True(same);
        Assert.Equal("Test", name);
    }
}
