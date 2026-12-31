// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Shell.Windows;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T077 RED (manifest T067a): ShellActions.CreateEditorShortcut via IShortcutCreator + injected desktop/exe/notice seams.
public sealed class EditorShortcutActionTests : IDisposable
{
    private const string Desktop = @"C:\Users\x\Desktop";
    private const string Exe = @"C:\Program Files\OpenTURZX\OpenTurzx.App.exe";

    private sealed class P : IFilePicker { public string? PickFile(string filter) => null; }
    private sealed class L : IExternalLauncher { public void OpenFolder(string path) { } public void OpenUrl(string url) { } }
    private sealed class W : IWindowFactory { public void ShowSettingsImport(SettingsImportViewModel vm) { } public void ShowWeather() { } }
    private sealed class U : IUpdateCheck { public System.Threading.Tasks.Task CheckNowAsync() => System.Threading.Tasks.Task.CompletedTask; }
    private sealed class S : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => throw new InvalidOperationException();
        public void Apply(IReadOnlyList<SettingsImportRow> rows) => throw new InvalidOperationException();
    }

    private sealed class FakeCreator : IShortcutCreator
    {
        public readonly Dictionary<string, (string Target, string Args, string Dir)> Links = new(StringComparer.OrdinalIgnoreCase);
        public int Calls;
        public Exception? Throw;
        public string? IconPath;
        public void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory, string? iconPath)
        {
            IconPath = iconPath;
            Create(shortcutPath, targetPath, arguments, workingDirectory);
        }
        public void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory)
        {
            Calls++;
            if (Throw != null) throw Throw;
            Links[shortcutPath] = (targetPath, arguments, workingDirectory);
        }
        public ShortcutInfo? Read(string shortcutPath) => null;
        public bool Exists(string shortcutPath) => Links.ContainsKey(shortcutPath);
        public void Delete(string shortcutPath) => Links.Remove(shortcutPath);
    }

    private readonly string _temp = Directory.CreateTempSubdirectory("otx-lnk-").FullName;
    private string IconDir => Path.Combine(_temp, "icons");
    private string IconFile => Path.Combine(IconDir, "editor.ico");

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private ShellActions Make(IShortcutCreator c, List<string> notes, string? exe = Exe, List<string?>? reasons = null,
        string desktop = Desktop, string? iconDir = null) =>
        new(new P(), new L(), new W(), new U(), new S(), "s", "l",
            shortcuts: c, exePath: () => exe!, desktopDir: () => desktop, notice: (k, r) => { notes.Add(k); reasons?.Add(r); },
            iconDir: () => iconDir ?? IconDir);

    private static byte[] Asset(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllBytes(Path.Combine(dir.FullName, "src", "OpenTurzx.App", "Assets", name));
    }

    [Fact]
    public void Real_Lnk_Carries_Editor_Icon_Not_App_Icon()
    {
        string desktop = Path.Combine(_temp, "desktop");
        string exe = Path.Combine(_temp, "OpenTURZX.exe");
        File.WriteAllBytes(exe, Array.Empty<byte>());
        var notes = new List<string>();

        Make(new ShellLinkCreator(), notes, exe, desktop: desktop).CreateEditorShortcut();

        string lnk = Path.Combine(desktop, "OpenTURZX Editor.lnk");
        Assert.True(File.Exists(lnk));
        // Independent reader: WScript.Shell loads the saved .lnk; CreateShortcut on an existing file does not write.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        dynamic link = shell.CreateShortcut(lnk);
        Assert.Equal(IconFile + ",0", (string)link.IconLocation, ignoreCase: true);
        Assert.Equal(exe, (string)link.TargetPath, ignoreCase: true);
        Assert.Equal("--editor", (string)link.Arguments);
        byte[] written = File.ReadAllBytes(IconFile);
        Assert.Equal(Asset("editor.ico"), written);
        Assert.NotEqual(Asset("app.ico"), written);
        Assert.Equal(new[] { "set.editorshortcut.done" }, notes);
    }

    [Fact]
    public void Stale_Icon_With_Same_Length_Is_Replaced()
    {
        byte[] expected = Asset("editor.ico");
        Directory.CreateDirectory(IconDir);
        File.WriteAllBytes(IconFile, new byte[expected.Length]);
        var c = new FakeCreator();

        Make(c, new List<string>()).CreateEditorShortcut();

        Assert.Equal(IconFile, c.IconPath);
        Assert.Equal(expected, File.ReadAllBytes(IconFile));
    }

    [Fact]
    public void Locked_Icon_File_Is_Used_As_Is()
    {
        byte[] stale = { 1, 2, 3 };
        Directory.CreateDirectory(IconDir);
        File.WriteAllBytes(IconFile, stale);
        var c = new FakeCreator(); var notes = new List<string>();

        using (new FileStream(IconFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            Make(c, notes).CreateEditorShortcut();

        Assert.Equal(IconFile, c.IconPath);
        Assert.Equal(stale, File.ReadAllBytes(IconFile));
        Assert.Equal(new[] { "set.editorshortcut.done" }, notes);
    }

    [Fact]
    public void Icon_Dir_Not_Creatable_Still_Creates_Shortcut_With_App_Icon()
    {
        string blocked = Path.Combine(_temp, "blocked");
        File.WriteAllBytes(blocked, Array.Empty<byte>());
        var c = new FakeCreator(); var notes = new List<string>();

        Make(c, notes, iconDir: blocked).CreateEditorShortcut();

        Assert.Equal(1, c.Calls);
        Assert.Null(c.IconPath);
        Assert.Equal(new[] { "set.editorshortcut.done" }, notes);
    }

    [Fact]
    public void Writes_Lnk_With_Editor_Args_And_Exe_Dir()
    {
        var c = new FakeCreator(); var notes = new List<string>();
        var reasons = new List<string?>();
        Make(c, notes, Exe, reasons).CreateEditorShortcut();
        string key = Path.Combine(Desktop, "OpenTURZX Editor.lnk");
        Assert.True(c.Links.ContainsKey(key));
        Assert.Equal(Exe, c.Links[key].Target);
        Assert.Equal("--editor", c.Links[key].Args);
        Assert.Equal(Path.GetDirectoryName(Exe), c.Links[key].Dir);
        Assert.Equal(new[] { "set.editorshortcut.done" }, notes);
        Assert.Equal(new string?[] { null }, reasons);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(System.Runtime.InteropServices.COMException))]
    public void Creator_Throws_Reports_Error_Without_Rethrow(Type ex)
    {
        var thrownEx = (Exception)Activator.CreateInstance(ex)!;
        var c = new FakeCreator { Throw = thrownEx }; var notes = new List<string>(); var reasons = new List<string?>();
        var sut = Make(c, notes, Exe, reasons);
        var thrown = Record.Exception(() => sut.CreateEditorShortcut());
        Assert.Null(thrown);
        Assert.Equal(1, c.Calls);
        Assert.Equal(new[] { "set.editorshortcut.error" }, notes);
        Assert.Equal(new string?[] { thrownEx.Message }, reasons);
    }

    [Fact]
    public void Existing_Link_Is_Overwritten_Not_Duplicated()
    {
        var c = new FakeCreator(); var notes = new List<string>();
        var sut = Make(c, notes);
        sut.CreateEditorShortcut();
        sut.CreateEditorShortcut();
        Assert.Single(c.Links);
        Assert.Equal(2, c.Calls);
        Assert.Equal(2, notes.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Missing_Exe_Reports_Error_And_Skips_Create(string? exe)
    {
        var c = new FakeCreator(); var notes = new List<string>();
        Make(c, notes, exe).CreateEditorShortcut();
        Assert.Equal(0, c.Calls);
        Assert.Equal(new[] { "set.editorshortcut.error" }, notes);
    }
}
