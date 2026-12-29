// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T077 RED (manifest T067a): ShellActions.CreateEditorShortcut via IShortcutCreator + injected desktop/exe/notice seams.
public sealed class EditorShortcutActionTests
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

    private static ShellActions Make(FakeCreator c, List<string> notes, string? exe = Exe, List<string?>? reasons = null) =>
        new(new P(), new L(), new W(), new U(), new S(), "s", "l",
            shortcuts: c, exePath: () => exe!, desktopDir: () => Desktop, notice: (k, r) => { notes.Add(k); reasons?.Add(r); });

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
