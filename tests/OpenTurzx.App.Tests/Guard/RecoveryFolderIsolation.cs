// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Guard;

// App tests must never write recovery copies into the user's real folder: the user would get a restore prompt for test themes.
[Collection("Views")]
public sealed class RecoveryFolderIsolation
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero); }

    private static readonly string TempFolder = Path.Combine(Path.GetTempPath(), "OpenTURZX-tests", Guid.NewGuid().ToString("N"), "recovery");

    [ModuleInitializer]
    internal static void Isolate() => EditorWindow.DefaultRecoveryFolder = TempFolder;

    [Fact]
    public void EditorWindow_Autosave_UsesTempFolder_NotTheUsersFolder()
    {
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTURZX", "recovery");
        var document = new EditorDocument(new OpenThemeDocument { Name = "RecoveryIsolation", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => (Window)new EditorWindow(document, "recovery-isolation"));

        ui.Invoke(() =>
        {
            var autosave = (AutosaveService)typeof(EditorWindow).GetField("_autosave", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Assert.NotEqual(real, autosave.RecoveryFolder, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(TempFolder, autosave.RecoveryFolder);
            // Only reached when the folder is isolated, so the forced write cannot land in the real one.
            Assert.True(autosave.Tick("recovery-isolation", document, dirty: true, force: true));
            Assert.Equal(TempFolder, Path.GetDirectoryName(Assert.Single(autosave.RecoveryFiles("recovery-isolation"))));
            autosave.Discard("recovery-isolation");
            window.Close();
            return true;
        });
    }
}
