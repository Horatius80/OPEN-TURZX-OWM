// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T669: status bar "Restore saved copy" button; off-screen window on a temp .turtheme path.
[Collection("Views")]
public sealed class ThemeRestoreButtonTests : IDisposable
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero); }

    private readonly string _dir = Directory.CreateTempSubdirectory("t669-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string ThemePath => Path.Combine(_dir, "t.turtheme");

    private static OpenThemeDocument Model(string name) =>
        new()
        {
            Name = name, Canvas = new OpenCanvas { Width = 320, Height = 240 }, Background = "#FF000000",
            Elements = new List<OpenElement>
            {
                new OpenLabelElement
                {
                    Kind = "label", Id = "l", Title = "l", Text = "CPU", Visible = true, Alpha = 255, Width = 100,
                    Font = new OpenFont { Family = "Segoe UI", Fallback = Array.Empty<string>(), Size = 12, Align = "left", Color = "#FFFFFFFF" },
                },
            },
        };

    private static (EditorWindow Window, List<EditorDocument> Requested, bool[] Closed) Open(UiSession ui, string? themeKey) => ui.Invoke(() =>
    {
        var window = new EditorWindow(new EditorDocument(Model("Saved"), new FixedClock()), themeKey) { Loc = EditorSaveApplyTests.EnLoc(), ShowNoticeOverride = _ => { } };
        var requested = new List<EditorDocument>();
        var closed = new bool[1];
        window.DocumentRequested = (doc, _) => requested.Add(doc);
        window.Closed += (_, _) => closed[0] = true;
        UiSession.PlaceOffscreen(window);
        window.Show();
        return (window, requested, closed);
    });

    private static Button Restore(EditorWindow w)
    {
        var button = w.FindName("RestoreButton") as Button;
        Assert.True(button is not null, "RestoreButton missing");
        return button!;
    }

    private static void Save(EditorWindow w) => typeof(EditorWindow).GetMethod("Save", All)!.Invoke(w, new object[] { false });

    private static void Click(EditorWindow w) => Restore(w).RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public void NoCopy_Disabled()
    {
        using var ui = new UiSession();
        var (window, _, _) = Open(ui, ThemePath);
        Assert.False(ui.Invoke(() => Restore(window).IsEnabled));
    }

    [Fact]
    public void EmptyThemePath_Disabled()
    {
        using var ui = new UiSession();
        var (window, _, _) = Open(ui, null);
        Assert.False(ui.Invoke(() => Restore(window).IsEnabled));
    }

    [Fact]
    public void AfterSave_Enabled()
    {
        using var ui = new UiSession();
        var (window, _, _) = Open(ui, ThemePath);
        Assert.True(ui.Invoke(() => { Save(window); return Restore(window).IsEnabled; }));
        Assert.True(File.Exists(SaveService.RestorePath(ThemePath)));
    }

    [Fact]
    public void Click_RequestsDocumentFromCopy_AndCloses()
    {
        using var ui = new UiSession();
        var (window, requested, closed) = Open(ui, ThemePath);
        ui.Invoke(() =>
        {
            Save(window);
            using (var fs = File.Create(ThemePath)) OpenThemeWriter.Save(Model("Changed"), fs);
            Click(window);
            return true;
        });
        Assert.Equal("Saved", Assert.Single(requested).Model.Name);
        Assert.Equal(File.ReadAllBytes(SaveService.RestorePath(ThemePath)), File.ReadAllBytes(ThemePath));
        Assert.True(closed[0]);
    }

    [Fact]
    public void Click_UnreadableCopy_WindowStaysOpen()
    {
        using var ui = new UiSession();
        var (window, requested, closed) = Open(ui, ThemePath);
        ui.Invoke(() =>
        {
            Save(window);
            File.WriteAllBytes(SaveService.RestorePath(ThemePath), new byte[] { 1, 2, 3 });
            Click(window);
            return true;
        });
        Assert.Empty(requested);
        Assert.False(closed[0]);
    }

    // T802: after Restore the replacement window must keep the theme path so Save(false) writes the same file without a dialog.
    [Fact]
    public void Click_KeepsThemePath_SaveWritesSameFile_NoDialog()
    {
        using var ui = new UiSession();
        var (window, requested, _) = Open(ui, ThemePath);
        ui.Invoke(() =>
        {
            Save(window);
            using (var fs = File.Create(ThemePath)) OpenThemeWriter.Save(Model("Changed"), fs);
            Click(window);
            return true;
        });
        Assert.Equal("Saved", Assert.Single(requested).Model.Name);
        // Simulate the replacement window created with that themeKey; Save(false) must not ask for a path.
        ui.Invoke(() =>
        {
            int asked = 0;
            var replacement = new EditorWindow(Assert.Single(requested), ThemePath)
            {
                Loc = EditorSaveApplyTests.EnLoc(),
                ShowNoticeOverride = _ => { },
                SavePathOverride = () => { asked++; return null; },
            };
            UiSession.PlaceOffscreen(replacement);
            replacement.Show();
            Save(replacement);
            Assert.Equal(0, asked);
            Assert.Equal(File.ReadAllBytes(SaveService.RestorePath(ThemePath)), File.ReadAllBytes(ThemePath));
            replacement.Close();
            return true;
        });
    }
}
