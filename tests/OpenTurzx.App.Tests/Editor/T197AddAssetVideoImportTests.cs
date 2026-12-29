// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T197: AddAsset routes video files through VideoImportRunner (fake host, no ffmpeg, no dialog, off-screen window).
[Collection("Views")]
public class T197AddAssetVideoImportTests
{
    private sealed class MemClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero); }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Exe, List<string> Args)> Runs = new();
        public int ConvertExit;
        public int SrcW = 320, SrcH = 240, ResW = 480, ResH = 1920;
        public byte[] Converted = Mp4(1);
        private int _probes;

        public FakeHost(bool tools = true)
        {
            if (!tools) return;
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"));
        }

        // T617: conversion runs only; the still extraction before the adjust dialog is not a conversion.
        public int Converts => Runs.Count(r => r.Exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) && !r.Args.Contains("-frames:v"));

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add((exePath, args.ToList()));
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return _probes++ == 0 ? new VideoToolOutput(0, SrcW + "x" + SrcH + "\r\n", "") : new VideoToolOutput(0, ResW + "x" + ResH + "\r\n", "");
            if (args.Contains("-frames:v")) // T617: still extraction before the adjust dialog
            {
                var png = args[^2];
                Directory.CreateDirectory(Path.GetDirectoryName(png)!);
                File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg=="));
                Files.Add(png);
                return new VideoToolOutput(0, "", "");
            }
            if (ConvertExit != 0) return new VideoToolOutput(ConvertExit, "", "boom");
            var output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, Converted);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) => Files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private static byte[] Mp4(byte salt)
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = salt;
        return b;
    }

    private sealed class Rig : IDisposable
    {
        public UiSession Ui = new();
        public EditorWindowOpener Opener = null!;
        public EditorWindow W = null!;
        public EditorDocument Doc = null!;
        public string Dir = Path.Combine(Path.GetTempPath(), "t197-" + Guid.NewGuid().ToString("N"));
        public string OutDir => Path.Combine(Dir, "out");

        public Rig(FakeHost host, string? file)
        {
            Directory.CreateDirectory(OutDir);
            EditorDocument New() => new(new OpenThemeDocument { Name = "T197", Canvas = new OpenCanvas { Width = 480, Height = 1920 } }, new MemClock());
            Opener = new EditorWindowOpener(() => null, _ => New(), () => New(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() =>
            {
                Opener.OpenTheme("Alpha");
                W = Opener.Windows[0];
                Doc = W.Document!;
                W.VideoToolHostOverride = host;
                W.VideoOutputDirectoryOverride = OutDir;
                W.AddAssetPathOverride = () => file;
                W.VideoAdjustOverride = (_, _, _) => new VideoTransform(); // T617: answer Apply (identity), no modal dialog
                return true;
            });
        }

        public string File_(string name, byte[] bytes)
        {
            var p = Path.Combine(Dir, name);
            File.WriteAllBytes(p, bytes);
            return p;
        }

        public int Assets => Ui.Invoke(() => Doc.Model.Assets.Count);
        public string Report => Ui.Invoke(() => ((TextBox)W.FindName("ReportBox")).Text);

        public void Import()
        {
            Ui.Invoke(() =>
            {
                var b = (Button)Find(W, "Edt.Assets.Import")!;
                ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
            // The UIA click is queued on the dispatcher: wait until AddAsset reported (or 2 s for the no-report cancel path).
            var end = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < end && Report.Length == 0) Thread.Sleep(25);
        }

        public void Dispose()
        {
            Ui.Invoke(() => { Opener.CloseAll(); return true; });
            Ui.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static System.Windows.FrameworkElement? Find(System.Windows.DependencyObject root, string id)
    {
        if (root is System.Windows.FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    private static Rig Make(FakeHost host, string name, byte[] bytes, out string path)
    {
        var dir = Path.Combine(Path.GetTempPath(), "t197src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return new Rig(host, path);
    }

    [Fact]
    public void WrongSizeMp4_IsConverted_ConvertedBytesStored_TempRemoved()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = Make(host, "clip.mp4", Mp4(2), out _);
        rig.Import();
        Assert.Equal(1, host.Converts);
        Assert.Equal(1, rig.Assets);
        Assert.Equal(Convert.ToBase64String(Mp4(7)), Convert.ToBase64String(rig.Ui.Invoke(() => rig.Doc.Model.Assets.Values.Single())));
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    [Fact]
    public void CorrectSizeMp4_NoConversion_SourceBytesStored()
    {
        var host = new FakeHost { SrcW = 480, SrcH = 1920 };
        using var rig = Make(host, "clip.mp4", Mp4(2), out _);
        rig.Import();
        Assert.Equal(0, host.Converts);
        Assert.Equal(Convert.ToBase64String(Mp4(2)), Convert.ToBase64String(rig.Ui.Invoke(() => rig.Doc.Model.Assets.Values.Single())));
    }

    [Fact]
    public void FfmpegMissing_ErrorShown_NothingImported_NoToolCall()
    {
        var host = new FakeHost(tools: false);
        using var rig = Make(host, "clip.mp4", Mp4(2), out _);
        rig.Import();
        Assert.Empty(host.Runs);
        Assert.Equal(0, rig.Assets);
        Assert.Contains("Check the video format", rig.Report);
    }

    [Fact]
    public void InvalidName_NameErrorShown_NothingImported_NoToolCall()
    {
        var host = new FakeHost();
        using var rig = Make(host, "my clip.mp4", Mp4(2), out _);
        rig.Import();
        Assert.Empty(host.Runs);
        Assert.Equal(0, rig.Assets);
        Assert.Contains("File name may contain only", rig.Report);
    }

    [Fact]
    public void ConvertFails_ThemeUnchanged_ErrorTextShown_TempRemoved()
    {
        var host = new FakeHost { ConvertExit = 1 };
        using var rig = Make(host, "clip.mp4", Mp4(2), out _);
        int depth = rig.Ui.Invoke(() => rig.Doc.History.UndoDepth);
        rig.Import();
        Assert.Equal(1, host.Converts);
        Assert.Equal(0, rig.Assets);
        Assert.Equal(depth, rig.Ui.Invoke(() => rig.Doc.History.UndoDepth));
        Assert.Contains("Check the video format", rig.Report);
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    [Fact]
    public void ResolutionMismatch_ThemeUnchanged_ReportNamesPanelSize()
    {
        var host = new FakeHost { ResW = 480, ResH = 1919 };
        using var rig = Make(host, "clip.mp4", Mp4(2), out _);
        rig.Import();
        Assert.Equal(0, rig.Assets);
        Assert.Contains("480x1920", rig.Report);
    }

    [Fact]
    public void PickerCancelled_NoChange_NoToolCall()
    {
        var host = new FakeHost();
        using var rig = new Rig(host, null);
        rig.Import();
        Assert.Empty(host.Runs);
        Assert.Equal(0, rig.Assets);
    }

    [Fact]
    public void Png_PathUnchanged_NoToolCall()
    {
        var host = new FakeHost();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
        using var rig = Make(host, "pic.png", png, out _);
        rig.Import();
        Assert.Empty(host.Runs);
        Assert.Equal(1, rig.Assets);
    }
}
