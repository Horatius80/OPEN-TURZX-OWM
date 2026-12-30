// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T242 slice 1: Save() checks name / bad chars / empty list / first item (A-132). Fake IO only.
// T403: File.Apply = save, then the ApplyTheme seam (window tests use a temp folder).
[Collection("Views")]
public class EditorSaveApplyTests
{
    private const string BadName = "edt.msg.save.badname";
    private const string Empty = "edt.msg.save.empty";
    private const string FirstItem = "edt.msg.save.firstitem";

    private static OpenElement Image() => new OpenImageElement { Kind = "image", Id = "bg", Title = "bg", Source = "bg.png" };
    private static OpenElement Bar() => new OpenBarElement { Kind = "bar", Id = "b1", Title = "b1" };

    private static (EditorViewModel Vm, MemFs Fs, List<string> Keys, List<string> Failures) Make(
        string? name, IReadOnlyList<OpenElement> elements, string background = "#000000")
    {
        var doc = new EditorDocument(
            new OpenThemeDocument
            {
                Name = name!,
                Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                Background = background,
                Elements = elements,
            },
            new Clock());
        var fs = new MemFs();
        var save = new SaveService(fs, new AutosaveService(fs, new Clock(), "work/recovery"));
        var vm = new EditorViewModel(doc, new ClipboardService(new Clip()), save, new ViewTransform(), "themes/t.turtheme");
        var keys = new List<string>();
        var failures = new List<string>();
        vm.MessageRaised += (k, _) => keys.Add(k);
        vm.SaveFailed += e => failures.Add(e);
        return (vm, fs, keys, failures);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a:b")]
    [InlineData("a/b")]
    [InlineData("a?b")]
    [InlineData("a<b")]
    [InlineData("a|b")]
    [InlineData("a\tb")]
    [InlineData(null)]
    public void BadName_RaisesBadNameKey_AndWritesNothing(string? name)
    {
        var (vm, fs, keys, _) = Make(name, new List<OpenElement> { Image() });
        Assert.Equal(BadName, vm.ValidateSave());
        Assert.False(vm.Save());
        Assert.Equal(BadName, Assert.Single(keys));
        Assert.Empty(fs.Files);
        Assert.Equal(0, fs.Writes);
    }

    [Fact]
    public void EmptyList_RaisesEmptyKey_AndWritesNothing()
    {
        var (vm, fs, keys, _) = Make("Ok", new List<OpenElement>());
        Assert.False(vm.Save());
        Assert.Equal(Empty, Assert.Single(keys));
        Assert.Equal(0, fs.Writes);
    }

    [Fact]
    public void EmptyList_WithColourBackground_IsEmptyNotFirstItem()
    {
        var (vm, fs, keys, _) = Make("Ok", new List<OpenElement>(), "#FF112233");
        Assert.False(vm.Save());
        Assert.Equal(Empty, Assert.Single(keys));
        Assert.Equal(0, fs.Writes);
    }

    [Fact]
    public void FirstItemNotMedia_RaisesFirstItemKey_AndWritesNothing()
    {
        var (vm, fs, keys, _) = Make("Ok", new List<OpenElement> { Bar() });
        Assert.False(vm.Save());
        Assert.Equal(FirstItem, Assert.Single(keys));
        Assert.Equal(0, fs.Writes);
    }

    [Fact]
    public void CheckOrder_BadNameBeatsEmptyBeatsFirstItem()
    {
        Assert.Equal(BadName, Make("a:b", new List<OpenElement>()).Vm.ValidateSave());
        Assert.Equal(Empty, Make("Ok", new List<OpenElement>()).Vm.ValidateSave());
        Assert.Equal(FirstItem, Make("Ok", new List<OpenElement> { Bar() }).Vm.ValidateSave());
    }

    [Fact]
    public void ValidImageFirst_SavesWithoutMessage()
    {
        var (vm, fs, keys, failures) = Make("Ok", new List<OpenElement> { Image() });
        Assert.Null(vm.ValidateSave());
        Assert.True(vm.Save());
        Assert.Empty(keys);
        Assert.Empty(failures);
        Assert.True(fs.Files.ContainsKey("themes/t.turtheme"));
    }

    [Fact]
    public void ImageWithEmptySource_PassesFirstItemRule()
    {
        var img = new OpenImageElement { Kind = "image", Id = "bg", Title = "bg", Source = "" };
        Assert.Null(Make("Ok", new List<OpenElement> { img }).Vm.ValidateSave());
    }

    [Fact]
    public void ColourBackground_WithNonMediaFirstItem_StaysLegal()
    {
        var (vm, _, keys, _) = Make("Ok", new List<OpenElement> { Bar() }, "#FF112233");
        Assert.Null(vm.ValidateSave());
        Assert.True(vm.Save());
        Assert.Empty(keys);
    }

    [Theory]
    [InlineData("con")]
    [InlineData("name.")]
    public void ReservedOrTrailingDot_Accepted_OrigParity(string name) =>
        Assert.Null(Make(name, new List<OpenElement> { Image() }).Vm.ValidateSave());

    // Runs File.Apply (or File.Save with choice 2) on a real window; returns one entry per seam call: "did the file exist?".
    private static List<bool> RunApply(string name, IReadOnlyList<OpenElement> elements, string path, bool viaSaveChoice = false)
    {
        var calls = new List<bool>();
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var doc = new EditorDocument(
                new OpenThemeDocument
                {
                    Name = name,
                    Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                    Background = "#FF000000",
                    Elements = elements,
                },
                new Clock());
            var window = new EditorWindow(doc, path) { ApplyTheme = () => { calls.Add(File.Exists(path)); return null; }, SaveChoiceOverride = () => 2, Loc = EnLoc(), ShowNoticeOverride = _ => { } };
            var command = ((EditorViewModel)window.DataContext).MenuCommands[viaSaveChoice ? "File.Save" : "File.Apply"]!;
            Assert.True(command.CanExecute(null));
            command.Execute(null);
            return true;
        });
        return calls;
    }

    internal static LocalizationService EnLoc()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json")))
                return new(new LocalizationOptions { ShippedDir = Path.Combine(d.FullName, "lang"), Setting = "en" });
        throw new FileNotFoundException("lang/en.json");
    }

    // T404: save-check errors are a modal Dlg.Notice (like the original), not a status strip message.
    private static List<(string Id, string Text)> RunSaveNotices(string name, IReadOnlyList<OpenElement> elements, string background, string path)
    {
        var notices = new List<(string, string)>();
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var doc = new EditorDocument(
                new OpenThemeDocument
                {
                    Name = name,
                    Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                    Background = background,
                    Elements = elements,
                },
                new Clock());
            var window = new EditorWindow(doc, path)
            {
                Loc = EnLoc(),
                ShowNoticeOverride = d => notices.Add((
                    System.Windows.Automation.AutomationProperties.GetAutomationId(d),
                    string.Join("|", Texts(d)))),
            };
            ((EditorViewModel)window.DataContext).Save();
            return true;
        });
        return notices;
    }

    private static IEnumerable<string> Texts(System.Windows.DependencyObject node)
    {
        if (node is System.Windows.Controls.TextBlock block) yield return block.Text;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(node).OfType<System.Windows.DependencyObject>())
            foreach (var text in Texts(child)) yield return text;
    }

    [Theory]
    [InlineData("a:b", true, "#FF000000", "Name input invalid")]
    [InlineData("Ok", false, "#FF000000", "Can not save empty theme")]
    [InlineData("Ok", true, "#000000", "The first item in the list of controls must be a background image or video control.")]
    public void SaveCheckError_ShowsOneNoticeDialog(string name, bool withElement, string background, string expected) => InTempFolder(folder =>
    {
        var elements = withElement ? new List<OpenElement> { Bar() } : new List<OpenElement>();
        var notice = Assert.Single(RunSaveNotices(name, elements, background, Path.Combine(folder, "t.turtheme")));
        Assert.Equal("Dlg.Notice", notice.Id);
        Assert.Contains(expected, notice.Text);
    });

    [Fact]
    public void ValidSave_ShowsNoNoticeDialog() => InTempFolder(folder =>
        Assert.Empty(RunSaveNotices("Ok", new List<OpenElement> { Bar() }, "#FF000000", Path.Combine(folder, "t.turtheme"))));

    private static void InTempFolder(Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("t403-").FullName;
        try { test(folder); }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Apply_ValidTheme_SavesThenAppliesOnce(bool viaSaveChoice) => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        Assert.True(Assert.Single(RunApply("Ok", new List<OpenElement> { Image() }, path, viaSaveChoice)));
    });

    [Fact]
    public void Apply_ColourBackgroundWithNonMediaFirstItem_Applies() => InTempFolder(folder =>
        Assert.Single(RunApply("Ok", new List<OpenElement> { Bar() }, Path.Combine(folder, "t.turtheme"))));

    [Theory]
    [InlineData("a:b", true)]
    [InlineData("Ok", false)]
    public void Apply_InvalidTheme_NeitherSavesNorApplies(string name, bool withElement) => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        var elements = withElement ? new List<OpenElement> { Image() } : new List<OpenElement>();
        Assert.Empty(RunApply(name, elements, path));
        Assert.False(File.Exists(path));
    });

    [Fact]
    public void Apply_ReturnsError_ShowsItAndKeepsTheSavedTheme() => InTempFolder(folder =>
    {
        const string error = "Device did not answer";
        var path = Path.Combine(folder, "t.turtheme");
        using var ui = new UiSession();
        var (status, report, closed) = ui.Invoke(() =>
        {
            var doc = new EditorDocument(
                new OpenThemeDocument
                {
                    Name = "Ok",
                    Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                    Background = "#FF000000",
                    Elements = new List<OpenElement> { Bar() },
                },
                new Clock());
            var window = new EditorWindow(doc, path) { ApplyTheme = () => error, Loc = EnLoc(), ShowNoticeOverride = _ => { } };
            var isClosed = false;
            window.Closed += (_, _) => isClosed = true;
            ((EditorViewModel)window.DataContext).MenuCommands["File.Apply"]!.Execute(null);
            var strip = (System.Windows.FrameworkElement)window.FindName("StatusStrip");
            var message = (System.Windows.Controls.TextBlock)strip.FindName("MessageText");
            return (message.Text, ((System.Windows.Controls.TextBox)window.FindName("ReportBox")).Text, isClosed);
        });
        Assert.True(File.Exists(path));
        Assert.Equal(error, report);
        Assert.Equal(error, status);
        Assert.False(closed);
    });

    [Fact]
    public void Apply_WriteFails_DoesNotApply() => InTempFolder(folder =>
        // The target path is an existing folder, so the write itself fails.
        Assert.Empty(RunApply("Ok", new List<OpenElement> { Image() }, folder + Path.DirectorySeparatorChar + Directory.CreateDirectory(Path.Combine(folder, "t.turtheme")).Name)));

    // T710: a real window with no theme key (new unsaved theme). SavePathOverride is always set: a real dialog hangs.
    private static void WithNewWindow(string name, IReadOnlyList<OpenElement> elements, Func<string?> pick,
        Action<EditorWindow, EditorDocument, List<bool>, List<int>> act)
    {
        var applies = new List<bool>();
        var asks = new List<int>();
        var previousAdd = EditorWindow.LibraryAdd;
        EditorWindow.LibraryAdd = _ => ("fake-id", null); // T719: never reach the real user library
        var previousSave = EditorWindow.LibrarySave;
        EditorWindow.LibrarySave = (_, _) => null; // T842: the save after the add goes here, not to a leftover hook
        try
        {
            using var ui = new UiSession();
            ui.Invoke(() =>
            {
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = name,
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = elements,
                    },
                    new Clock());
                var window = new EditorWindow(doc, null) { SavePathOverride = () => { asks.Add(0); return pick(); }, SaveChoiceOverride = () => 2, Loc = EnLoc(), ShowNoticeOverride = _ => { } };
                window.ApplyTheme = () => { applies.Add(File.Exists(((EditorViewModel)window.DataContext).ThemePath)); return null; };
                act(window, doc, applies, asks);
                return true;
            });
        }
        finally
        {
            EditorWindow.LibraryAdd = previousAdd;
            EditorWindow.LibrarySave = previousSave;
        }
    }

    // T723: the suggestion comes from the library hook only while the theme has no file yet.
    [Fact]
    public void T723_SuggestedSaveName_UsesLibraryNameForNewTheme_OwnNameOnceSaved() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.otheme");
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => path, (window, doc, _, _) =>
        {
            var previous = EditorWindow.LibraryFreeName;
            try
            {
                EditorWindow.LibraryFreeName = null;
                Assert.Equal("Ok", window.SuggestedSaveName());
                EditorWindow.LibraryFreeName = name => name + "_001";
                Assert.Equal("Ok_001", window.SuggestedSaveName());

                Invoke(window, "File.Save");

                Assert.Equal(path, ((EditorViewModel)window.DataContext).ThemePath);
                // T749 (c72ab806): Save As sets the theme name to the saved file name ("t").
                Assert.Equal("t", window.SuggestedSaveName());
                Assert.Equal("t", doc.Model.Name);
            }
            finally { EditorWindow.LibraryFreeName = previous; }
        });
    });

    // T719: new theme with a recording LibraryAdd fake (returns "lib-N") and a recording LibrarySave fake.
    private static void WithLibraryWindow(string name, Func<string?> pick,
        Action<EditorWindow, List<string>, List<string>, List<bool>> act)
    {
        var adds = new List<string>();
        var saves = new List<string>();
        var applies = new List<bool>();
        var previousAdd = EditorWindow.LibraryAdd;
        var previousSave = EditorWindow.LibrarySave;
        EditorWindow.LibraryAdd = p => { adds.Add(p); return ($"lib-{adds.Count}", null); };
        EditorWindow.LibrarySave = (id, _) => { saves.Add(id); return null; };
        try
        {
            using var ui = new UiSession();
            ui.Invoke(() =>
            {
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = name,
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = new List<OpenElement> { Image() },
                    },
                    new Clock());
                var window = new EditorWindow(doc, null) { SavePathOverride = pick, SaveChoiceOverride = () => 2 };
                window.ApplyTheme = () => { applies.Add(true); return null; };
                act(window, adds, saves, applies);
                return true;
            });
        }
        finally
        {
            EditorWindow.LibraryAdd = previousAdd;
            EditorWindow.LibrarySave = previousSave;
        }
    }

    [Fact]
    public void T719_NewTheme_Apply_AddsToLibraryOnceAndAppliesOnce() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.otheme");
        WithLibraryWindow("Ok", () => path, (window, adds, saves, applies) =>
        {
            Invoke(window, "File.Apply");
            Assert.Single(adds);
            Assert.Equal(path, adds[0]);
            Assert.Equal(path, ((EditorViewModel)window.DataContext).ThemePath);
            Assert.Equal(new[] { true }, applies);
        });
    });

    [Fact]
    public void T719_NewTheme_ApplyAgain_AddsOnce_SavesWithReturnedId_OneDialog() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.otheme");
        int dialogs = 0;
        WithLibraryWindow("Ok", () => { dialogs++; return path; }, (window, adds, saves, applies) =>
        {
            Invoke(window, "File.Apply");
            Invoke(window, "File.Apply");
            Assert.Single(adds);
            Assert.Equal(new[] { "lib-1" }, saves);
            Assert.Equal(2, applies.Count);
        });
        Assert.Equal(1, dialogs);
    });

    [Fact]
    public void T719_NewTheme_FileSave_AddsOnce() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.otheme");
        WithLibraryWindow("Ok", () => path, (window, adds, saves, applies) =>
        {
            Invoke(window, "File.Save");
            Assert.Single(adds);
            Assert.Equal(path, ((EditorViewModel)window.DataContext).ThemePath);
        });
    });

    // T720 edge case 5: a theme opened from a file (themeKey set) is not a library add.
    [Fact]
    public void T720_FileTheme_ApplyAndSaveAs_NeverCallLibraryAdd() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.otheme");
        int adds = 0;
        var previousAdd = EditorWindow.LibraryAdd;
        EditorWindow.LibraryAdd = _ => { adds++; return ("fake-id", null); };
        try
        {
            using var ui = new UiSession();
            ui.Invoke(() =>
            {
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = "Ok",
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = new List<OpenElement> { Image() },
                    },
                    new Clock());
                // themeKey = a 9-char ARGB background file path: a file theme, not a library id.
                var window = new EditorWindow(doc, path) { SavePathOverride = () => path, SaveChoiceOverride = () => 2 };
                Invoke(window, "File.Apply");
                Invoke(window, "File.SaveAs");
                Assert.Equal(0, adds);
                Assert.Equal(path, ((EditorViewModel)window.DataContext).ThemePath);
                return true;
            });
        }
        finally
        {
            EditorWindow.LibraryAdd = previousAdd;
        }
    });

    // T720 edge case 8: a library save error keeps the window dirty.
    [Fact]
    public void T720_LibraryTheme_LibrarySaveError_KeepsWindowDirty()
    {
        var previousSave = EditorWindow.LibrarySave;
        EditorWindow.LibrarySave = (_, _) => "boom";
        try
        {
            using var ui = new UiSession();
            ui.Invoke(() =>
            {
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = "Ok",
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = new List<OpenElement> { Image() },
                    },
                    new Clock());
                var window = new EditorWindow(doc, "t720-lib-id") { SaveChoiceOverride = () => 2 };
                doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));
                Invoke(window, "File.Apply");
                Assert.False(doc.History.IsAtSavedPoint);
                return true;
            });
        }
        finally
        {
            EditorWindow.LibrarySave = previousSave;
        }
    }

    // T1082: the library reload the composed host wires meets a failing device: no crash, the editor stays open.
    [Fact]
    public void T1082_SaveAndApply_ThrowingLibraryReload_DoesNotCrashOrClose() => InTempFolder(folder =>
    {
        var previous = (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName,
            EditorWindow.PreviewRefresh, EditorWindow.LibraryKeepRestoreCopy, EditorWindow.LibraryHasRestoreCopy, EditorWindow.LibraryRestore);
        try
        {
            using var ui = UiSession.OnApplicationThread();
            ui.Invoke(() =>
            {
                var devices = new FailingDevice("t1082-lib-id");
                new OpenTurzx.App.Shell.MainWindowHost(folder, "en", true, deviceSource: devices, detailStore: devices, detailSink: devices).Show();
                // Only LibraryReload stays real; the other hooks must not touch a library.
                EditorWindow.LibrarySave = (_, _) => null;
                (EditorWindow.PreviewRefresh, EditorWindow.LibraryKeepRestoreCopy) = (null, null);
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = "Ok",
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = new List<OpenElement> { Image() },
                    },
                    new Clock());
                var window = new EditorWindow(doc, "t1082-lib-id") { UnsavedChoiceOverride = () => 3, SaveChoiceOverride = () => 2, Loc = EnLoc(), ShowNoticeOverride = _ => { } };
                var closed = 0;
                window.Closed += (_, _) => closed++;
                doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));

                window.Close();

                Assert.Equal(1, devices.Applies);
                Assert.Equal(0, closed);
                Assert.True(doc.History.IsAtSavedPoint);
                window.Close(); // the theme is saved: this one closes
                return true;
            });
        }
        finally
        {
            (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName,
                EditorWindow.PreviewRefresh, EditorWindow.LibraryKeepRestoreCopy, EditorWindow.LibraryHasRestoreCopy, EditorWindow.LibraryRestore) = previous;
        }
    });

    private sealed class FailingDevice(string themeId) : OpenTurzx.App.ViewModels.IDeviceSource,
        OpenTurzx.App.ViewModels.IDeviceSettingsStore, OpenTurzx.App.ViewModels.ILiveDeviceSink
    {
        public int Applies;
        public IReadOnlyList<OpenTurzx.App.ViewModels.DeviceInfo> Devices { get; } =
            new[] { new OpenTurzx.App.ViewModels.DeviceInfo("dev1", "dev1", OpenTurzx.App.ViewModels.DeviceConnectionState.Connected, 0) };
        public event EventHandler? Changed { add { } remove { } }
        public bool Forget(string id) => false;
        public OpenTurzx.App.ViewModels.DeviceSettingsDto Load(string stableId) =>
            new(stableId, 50, false, 0, 0, 0, 0, 0, themeId, Array.Empty<OpenTurzx.App.ViewModels.ScheduleRowDto>());
        public void Save(string stableId, OpenTurzx.App.ViewModels.DeviceSettingsDto settings) { }
        public void StopRun(string id) { }
        public void ApplyBrightness(string id, int percent) { }
        public void ApplyDisplay(string id, int rotation, int flip) { }
        public void ApplyModes(string id, int startMode, int offlineMode) { }
        public void ApplyTheme(string id, string? theme)
        {
            Applies++;
            throw new IOException("device gone");
        }
    }

    [Fact]
    public void T719_NewTheme_SaveAsCancelled_AddsNothing() => InTempFolder(folder =>
    {
        WithLibraryWindow("Ok", () => null, (window, adds, saves, applies) =>
        {
            Invoke(window, "File.Apply");
            Assert.Empty(adds);
            Assert.Empty(applies);
        });
    });

    [Fact]
    public void T719_NewTheme_AddFails_KeepsFileDirtyNoApply_RetriesAddOnNextApply() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.otheme");
        int calls = 0;
        WithLibraryWindow("Ok", () => path, (window, adds, saves, applies) =>
        {
            EditorWindow.LibraryAdd = _ => { calls++; return calls == 1 ? (null, "boom") : ("lib-2", null); };
            Invoke(window, "File.Apply");
            Assert.Empty(applies);
            Invoke(window, "File.Apply");
            Assert.Equal(2, calls);
            Assert.Single(applies);
        });
    });

    private static void Invoke(EditorWindow window, string command) =>
        ((EditorViewModel)window.DataContext).MenuCommands[command]!.Execute(null);

    [Fact]
    public void T710_Apply_NewTheme_AsksOnceThenSavesAndAppliesOnce() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => path, (window, doc, applies, asks) =>
        {
            Invoke(window, "File.Apply");
            Assert.Single(asks);
            Assert.Equal(new[] { true }, applies);
            Assert.Equal(path, ((EditorViewModel)window.DataContext).ThemePath);
            Assert.True(doc.History.IsAtSavedPoint);
        });
    });

    [Fact]
    public void T710_Apply_NewTheme_SaveAsCancelled_WritesNothingAndDoesNotApply() => InTempFolder(folder =>
    {
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => null, (window, doc, applies, asks) =>
        {
            doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));
            Invoke(window, "File.Apply");
            Assert.Single(asks);
            Assert.Empty(applies);
            Assert.Equal("", ((EditorViewModel)window.DataContext).ThemePath);
            Assert.False(doc.History.IsAtSavedPoint);
            Assert.Empty(Directory.GetFiles(folder));
        });
    });

    [Theory]
    [InlineData("a:b", true)]
    [InlineData("Ok", false)]
    public void T710_Apply_NewTheme_InvalidName_NoDialogNoApplyNoFile(string name, bool withElement) => InTempFolder(folder =>
    {
        var elements = withElement ? new List<OpenElement> { Image() } : new List<OpenElement>();
        var path = Path.Combine(folder, "t.turtheme");
        WithNewWindow(name, elements, () => path, (window, doc, applies, asks) =>
        {
            Invoke(window, "File.Apply");
            Assert.Empty(asks);
            Assert.Empty(applies);
            Assert.Empty(Directory.GetFiles(folder));
        });
    });

    [Fact]
    public void T710_Apply_NewTheme_WriteFails_ThenGoodPath_AsksAgainAndAppliesOnce() => InTempFolder(folder =>
    {
        var blocked = Path.Combine(folder, "blocked");
        Directory.CreateDirectory(blocked); // an existing folder at the target: the write fails
        var good = Path.Combine(folder, "t.turtheme");
        var next = blocked;
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => next, (window, doc, applies, asks) =>
        {
            Invoke(window, "File.Apply");
            Assert.Single(asks);
            Assert.Empty(applies);
            Assert.Equal("", ((EditorViewModel)window.DataContext).ThemePath);

            next = good;
            Invoke(window, "File.Apply");
            Assert.Equal(2, asks.Count);
            Assert.Equal(new[] { true }, applies);
            Assert.Equal(good, ((EditorViewModel)window.DataContext).ThemePath);
        });
    });

    [Fact]
    public void T710_Apply_NewTheme_ApplyTwiceAfterSuccess_AsksOnceAppliesTwice() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        // T842: the second apply saves through the static LibrarySave hook; a hook left by an earlier test
        // that composed the main window rejects "fake-id". WithNewWindow must not let it through.
        var previousSave = EditorWindow.LibrarySave;
        EditorWindow.LibrarySave = (_, _) => "stale hook from an earlier test";
        try
        {
            WithNewWindow("Ok", new List<OpenElement> { Image() }, () => path, (window, doc, applies, asks) =>
            {
                Invoke(window, "File.Apply");
                Invoke(window, "File.Apply");
                Assert.Single(asks);
                Assert.Equal(new[] { true, true }, applies);
            });
        }
        finally { EditorWindow.LibrarySave = previousSave; }
    });

    [Fact]
    public void T710_Close_DirtyNewTheme_SaveChoice_AsksOnceWritesAndCloses() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => path, (window, doc, applies, asks) =>
        {
            doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));
            window.UnsavedChoiceOverride = () => 1; // save
            window.Close();
            Assert.Single(asks);
            Assert.True(File.Exists(path));
            Assert.Empty(applies);
        });
    });

    [Fact]
    public void T710_Close_DirtyNewTheme_Cancel_StaysDirtyAndWritesNothing() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => path, (window, doc, applies, asks) =>
        {
            doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));
            window.UnsavedChoiceOverride = () => 0; // cancel: never use the real modal here
            window.Close();
            Assert.Empty(asks);
            Assert.False(doc.History.IsAtSavedPoint);
            Assert.False(File.Exists(path));
            window.UnsavedChoiceOverride = () => 2; // discard, so the window closes for cleanup
            window.Close();
        });
    });

    [Fact]
    public void T717_Close_LibraryTheme_SaveChoice_NoDialog_SavesInPlace()
    {
        var saved = new List<string>();
        var asks = 0;
        var previous = EditorWindow.LibrarySave;
        EditorWindow.LibrarySave = (id, _) => { saved.Add(id); return null; };
        try
        {
            using var ui = new UiSession();
            ui.Invoke(() =>
            {
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = "Ok",
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = new List<OpenElement> { Image() },
                    },
                    new Clock());
                var window = new EditorWindow(doc, "t717-library-id")
                {
                    SavePathOverride = () => { asks++; return null; },
                    SaveChoiceOverride = () => 2,
                    UnsavedChoiceOverride = () => 1, // save
                };
                doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));
                window.Close();
                window.UnsavedChoiceOverride = () => 2; // if still open, discard during cleanup
                Assert.Equal(0, asks);
                Assert.Equal(new[] { "t717-library-id" }, saved);
                Assert.True(doc.History.IsAtSavedPoint);
                return true;
            });
        }
        finally
        {
            EditorWindow.LibrarySave = previous;
        }
    }

    // Runs File.Export on a real window with the path seam; returns the number of ApplyTheme calls.
    private static int RunExport(string name, IReadOnlyList<OpenElement> elements, string? background, Func<string?>? pathOverride, out bool canExecute)
    {
        var applied = 0;
        var can = false;
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var doc = new EditorDocument(
                new OpenThemeDocument
                {
                    Name = name,
                    Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                    Background = background ?? "",
                    Elements = elements,
                },
                new Clock());
            // Only a 9-char ARGB background gets a theme key: a theme key alone makes HasBackground true (EditorViewModel.cs:49).
            var themeKey = background is { Length: 9 } ? Path.Combine(Path.GetTempPath(), "unused-" + Guid.NewGuid().ToString("N") + ".turtheme") : null;
            var window = new EditorWindow(doc, themeKey)
            {
                ApplyTheme = () => { applied++; return null; },
                ExportPathOverride = pathOverride,
                SaveChoiceOverride = () => 2,
            };
            var command = ((EditorViewModel)window.DataContext).MenuCommands["File.Export"]!;
            can = command.CanExecute(null);
            if (can) command.Execute(null);
            return true;
        });
        canExecute = can;
        return applied;
    }

    private static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !(Directory.Exists(Path.Combine(d.FullName, "lang")) && Directory.Exists(Path.Combine(d.FullName, "src")))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    [Fact]
    public void Export_WithBackground_CommandEnabled() => InTempFolder(folder =>
    {
        RunExport("Ok", new List<OpenElement> { Image() }, "#FF000000", () => null, out var can);
        Assert.True(can);
    });

    [Fact]
    public void Export_WithoutBackground_CommandDisabled() => InTempFolder(folder =>
    {
        RunExport("Ok", new List<OpenElement>(), "#000000", () => null, out var can);
        Assert.False(can);
    });

    [Fact]
    public void Export_CallsExportWithPathOverride_WritesFileToTempDir() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "exported.turtheme");
        var applied = RunExport("Ok", new List<OpenElement> { Bar() }, "#FF000000", () => path, out var can);
        Assert.True(can);
        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(0, applied);
    });

    [Fact]
    public void Export_NullOverride_WritesNothing() => InTempFolder(folder =>
    {
        var applied = RunExport("Ok", new List<OpenElement> { Image() }, "#FF000000", () => null, out var can);
        Assert.True(can);
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Equal(0, applied);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Export_ReportsWriteOutcome(bool fails) => InTempFolder(folder =>
    {
        var path = fails ? Path.Combine(folder, "missing", "exported.turtheme") : Path.Combine(folder, "exported.turtheme");
        using var ui = new UiSession();
        var (status, report) = ui.Invoke(() =>
        {
            var doc = new EditorDocument(
                new OpenThemeDocument
                {
                    Name = "Ok",
                    Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                    Background = "#FF000000",
                    Elements = new List<OpenElement> { Bar() },
                },
                new Clock());
            var window = new EditorWindow(doc, Path.Combine(folder, "t.turtheme"))
            {
                Loc = EnLoc(),
                ExportPathOverride = () => path,
                SaveChoiceOverride = () => 2,
            };
            ((EditorViewModel)window.DataContext).MenuCommands["File.Export"]!.Execute(null);
            var strip = (System.Windows.FrameworkElement)window.FindName("StatusStrip");
            var message = (System.Windows.Controls.TextBlock)strip.FindName("MessageText");
            return (message.Text, ((System.Windows.Controls.TextBox)window.FindName("ReportBox")).Text);
        });
        Assert.Equal(!fails, File.Exists(path));
        if (fails)
        {
            Assert.NotEmpty(report);
            Assert.Equal("Could not export exported.turtheme: " + report, status);
        }
        else
        {
            Assert.EndsWith(" " + path, report);
            Assert.DoesNotContain("Could not export", status);
        }
    });

    [Fact]
    public void Export_OverwritesExistingTarget() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "exported.turtheme");
        File.WriteAllText(path, "old");
        RunExport("Ok", new List<OpenElement> { Bar() }, "#FF000000", () => path, out _);
        Assert.NotEqual("old", File.ReadAllText(path));
        Assert.True(new FileInfo(path).Length > 0);
    });

    [Fact]
    public void Export_NeverAppliesTheme() => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "exported.turtheme");
        var applied = RunExport("a:b", new List<OpenElement> { Image() }, "#FF000000", () => path, out _);
        Assert.Equal(0, applied);
    });

    [Fact]
    public void Apply_NeverInvokesExportPathOverride() => InTempFolder(folder =>
    {
        var calls = 0;
        var path = Path.Combine(folder, "t.turtheme");
        using (var ui = new UiSession())
        {
            ui.Invoke(() =>
            {
                var doc = new EditorDocument(
                    new OpenThemeDocument
                    {
                        Name = "Ok",
                        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                        Background = "#FF000000",
                        Elements = new List<OpenElement> { Image() },
                    },
                    new Clock());
                var window = new EditorWindow(doc, path)
                {
                    ApplyTheme = () => null,
                    SaveChoiceOverride = () => 2,
                    ExportPathOverride = () => { calls++; return null; },
                };
                ((EditorViewModel)window.DataContext).MenuCommands["File.Apply"]!.Execute(null);
                return true;
            });
        }
        Assert.Equal(0, calls);
    });

    [Fact]
    public void Export_AccessDeniedTarget_ReturnsWrittenFalse()
    {
        var fs = new DenyFs();
        var export = new ExportService(fs);
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "Ok", Canvas = new OpenCanvas { Width = 480, Height = 1920 }, Background = "#FF000000", Elements = new List<OpenElement> { Bar() } },
            new Clock());
        var dry = export.DryRun(doc, new ExportOptions());
        var result = export.Export(dry, "target.turtheme", confirmed: true);
        Assert.False(result.Written);
        Assert.Null(result.Path);
    }

    [Fact]
    public void Export_ButtonAndIds_PresentInXamlAndUiIds() => InTempFolder(folder =>
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "OpenTurzx.App", "Views", "EditorWindow.xaml"));
        Assert.Contains("AutomationProperties.AutomationId=\"Edt.ExportTur\"", xaml);
        Assert.Contains("AutomationProperties.AutomationId=\"Edt.Tb.File.Export\"", xaml);
        Assert.Contains("Binding MenuCommands[File.Export]", xaml);
        var ids = File.ReadAllText(Path.Combine(root, "src", "OpenTurzx.App.ViewModels", "ui-ids.json"));
        Assert.Contains("\"Edt.ExportTur\"", ids);
        Assert.Contains("\"Edt.Tb.File.Export\"", ids);
    });

    [Fact]
    public void Export_LangKey_PresentInAllTenPacks() => InTempFolder(folder =>
    {
        var root = FindRepoRoot();
        string[] packs = { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" };
        foreach (var pack in packs)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "lang", pack + ".json")));
            Assert.True(doc.RootElement.TryGetProperty("edt.tb.file.export", out var v), "missing key in " + pack);
            Assert.False(string.IsNullOrWhiteSpace(v.GetString()), "empty value in " + pack);
        }
    });

    // T800: the theme is saved but the restore copy cannot be written (A-053).
    private const string RestoreFail = "edt.msg.restorecopyfail";

    [Theory]
    [InlineData(false, "disk full", 1)]
    [InlineData(true, "disk full", 1)]
    [InlineData(false, "", 0)]
    public void Save_RestoreCopyFails_SucceedsAndWarns(bool denied, string error, int warnings)
    {
        var doc = new EditorDocument(
            new OpenThemeDocument
            {
                Name = "Ok",
                Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                Background = "#FF000000",
                Elements = new List<OpenElement> { Image() },
            },
            new Clock());
        var fs = new RestoreFailFs(denied ? new UnauthorizedAccessException(error) : new IOException(error));
        var vm = new EditorViewModel(doc, new ClipboardService(new Clip()),
            new SaveService(fs, new AutosaveService(fs, new Clock(), "work/recovery")), new ViewTransform(), "themes/t.turtheme");
        var messages = new List<(string Key, (string Name, object Value)[] Args)>();
        vm.MessageRaised += (k, a) => messages.Add((k, a));

        Assert.True(vm.Save());

        var warned = messages.Where(m => m.Key == RestoreFail).ToList();
        Assert.Equal(warnings, warned.Count);
        if (warnings > 0) Assert.Equal(("error", (object)error), Assert.Single(warned[0].Args));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowSave_StatusStripEndsWithRestoreWarningOnlyWhenCopyFails(bool copyFails) => InTempFolder(folder =>
    {
        // A file named "restore" makes the restore folder impossible to create.
        if (copyFails) File.WriteAllText(Path.Combine(folder, "restore"), "x");
        var path = Path.Combine(folder, "t.turtheme");
        using var ui = new UiSession();
        var (status, saved) = ui.Invoke(() =>
        {
            var doc = new EditorDocument(
                new OpenThemeDocument
                {
                    Name = "Ok",
                    Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                    Background = "#FF000000",
                    Elements = new List<OpenElement> { Image() },
                },
                new Clock());
            var window = new EditorWindow(doc, path) { Loc = EnLoc(), ShowNoticeOverride = _ => { } };
            typeof(EditorWindow).GetMethod("Save", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                new[] { typeof(bool) })!.Invoke(window, new object[] { false });
            var strip = (System.Windows.FrameworkElement)window.FindName("StatusStrip");
            var message = (System.Windows.Controls.TextBlock)strip.FindName("MessageText");
            return (message.Text, File.Exists(path));
        });
        Assert.True(saved);
        if (copyFails)
        {
            Assert.StartsWith("Saved, but the restore copy failed: ", status);
            Assert.DoesNotContain("{error}", status);
        }
        else Assert.Equal("Saved: t.turtheme", status);
    });

    [Fact]
    public void RestoreCopyFailKey_IsInEveryPack()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var lang = Path.Combine(d.FullName, "lang");
            if (!File.Exists(Path.Combine(lang, "en.json"))) continue;
            var packs = Directory.GetFiles(lang, "*.json");
            Assert.Equal(13, packs.Length);
            foreach (var pack in packs)
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pack));
                Assert.True(json.RootElement.TryGetProperty(RestoreFail, out var value), pack);
                Assert.Contains("{error}", value.GetString());
            }
            return;
        }
        Assert.Fail("lang folder not found");
    }

    private sealed class RestoreFailFs(Exception failure) : IEditorFileSystem
    {
        private readonly MemFs _inner = new();
        public bool Exists(string path) => _inner.Exists(path);
        public byte[] ReadAllBytes(string path) => _inner.ReadAllBytes(path);
        public void WriteAllBytes(string path, byte[] bytes)
        {
            if (path.Contains("restore", StringComparison.Ordinal)) throw failure;
            _inner.WriteAllBytes(path, bytes);
        }
        public void Replace(string sourcePath, string destinationPath) => _inner.Replace(sourcePath, destinationPath);
        public void Delete(string path) => _inner.Delete(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => _inner.ListFiles(folder, searchPattern);
        public void CreateDirectory(string path) { }
    }

    private sealed class DenyFs : IEditorFileSystem
    {
        public bool Exists(string path) => false;
        public byte[] ReadAllBytes(string path) => throw new UnauthorizedAccessException();
        public void WriteAllBytes(string path, byte[] bytes) => throw new UnauthorizedAccessException();
        public void Replace(string sourcePath, string destinationPath) => throw new UnauthorizedAccessException();
        public void Delete(string path) => throw new UnauthorizedAccessException();
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) => throw new UnauthorizedAccessException();
    }

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class Clip : IClipboardStore
    {
        private string? _t;
        public void SetText(string text) => _t = text;
        public string? GetText() => _t;
    }

    private sealed class MemFs : IEditorFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public int Writes { get; private set; }
        public bool Exists(string path) => Files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes) { Writes++; Files[path] = bytes; }
        public void Replace(string sourcePath, string destinationPath)
        {
            Writes++;
            Files[destinationPath] = Files[sourcePath];
            Files.Remove(sourcePath);
        }
        public void Delete(string path) => Files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) =>
            Files.Keys.Where(f => Path.GetDirectoryName(f) == Path.GetDirectoryName(Path.Combine(folder, "x"))
                && f.EndsWith(searchPattern.TrimStart('*'), StringComparison.Ordinal)).ToList();
        public void CreateDirectory(string path) { }
    }

    // T718: the window's autosave is swapped for an in-memory one holding one recovery copy under its new-<guid> key.
    private static Func<int> SeedRecovery(EditorWindow window, EditorDocument doc)
    {
        const System.Reflection.BindingFlags np = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var autosave = new AutosaveService(new MemFs(), new Clock(), "work/recovery");
        typeof(EditorWindow).GetField("_autosave", np)!.SetValue(window, autosave);
        var key = (string)typeof(EditorWindow).GetField("_recoveryKey", np)!.GetValue(window)!;
        Assert.StartsWith("new-", key);
        Assert.True(autosave.Tick(key, doc, true, force: true));
        return () => autosave.RecoveryFiles(key).Count;
    }

    [Theory]
    [InlineData("File.Apply")]
    [InlineData("File.Save")]
    [InlineData("File.SaveAs")]
    public void T718_NewTheme_SuccessfulSaveAs_RemovesRecovery(string command) => InTempFolder(folder =>
    {
        var path = Path.Combine(folder, "t.turtheme");
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => path, (window, doc, applies, asks) =>
        {
            var recovery = SeedRecovery(window, doc);
            Assert.Equal(1, recovery());
            Invoke(window, command);
            Assert.True(File.Exists(path));
            Assert.Equal(0, recovery());
        });
    });

    [Theory]
    [InlineData("File.Apply", true)]
    [InlineData("File.Apply", false)]
    [InlineData("File.Save", true)]
    [InlineData("File.Save", false)]
    [InlineData("File.SaveAs", true)]
    [InlineData("File.SaveAs", false)]
    public void T718_NewTheme_CancelledOrFailedSaveAs_KeepsRecovery(string command, bool cancelled) => InTempFolder(folder =>
    {
        var blocked = Directory.CreateDirectory(Path.Combine(folder, "blocked")).FullName; // the write fails
        WithNewWindow("Ok", new List<OpenElement> { Image() }, () => cancelled ? null : blocked, (window, doc, applies, asks) =>
        {
            var recovery = SeedRecovery(window, doc);
            Invoke(window, command);
            Assert.Single(asks);
            Assert.Equal("", ((EditorViewModel)window.DataContext).ThemePath);
            Assert.Equal(1, recovery());
        });
    });

    // T882: Save As of a new theme under another path adds a new library entry, the first one stays.
    [Fact]
    public void T882_NewTheme_SaveAsOtherPath_AddsSecondEntry_NeverSavesFirst() => InTempFolder(folder =>
    {
        var pathA = Path.Combine(folder, "a.otheme");
        var pathB = Path.Combine(folder, "b.otheme");
        var next = pathA;
        WithLibraryWindow("Ok", () => next, (window, adds, saves, _) =>
        {
            Invoke(window, "File.Apply");
            next = pathB;
            Invoke(window, "File.SaveAs");
            Assert.Equal(new[] { pathA, pathB }, adds);
            Assert.Empty(saves);

            Invoke(window, "File.Apply");
            Assert.Equal(new[] { "lib-2" }, saves);

            // Save As to the same path (other casing) keeps the current entry.
            next = pathB.ToUpperInvariant();
            Invoke(window, "File.SaveAs");
            Assert.Equal(2, adds.Count);
            Assert.Equal(new[] { "lib-2", "lib-2" }, saves);
        });
    });
}
