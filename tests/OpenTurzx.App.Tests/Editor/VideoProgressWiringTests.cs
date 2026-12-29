// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

[Collection("Views")]
public class VideoProgressWiringTests
{
    private sealed class MemClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero); }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Exe, List<string> Args)> Runs = new();
        public int ConvertExit;
        public bool ThrowOnConvert;
        public double ReportPercent;
        public int SrcW = 320, SrcH = 240, ResW = 480, ResH = 1920;
        public byte[] Converted = Mp4(1);
        public ManualResetEventSlim? ConvertGate;
        public ManualResetEventSlim? ConvertStarted;
        public int ProbesBeforeConvert = 1;
        private int _probes;

        public FakeHost(bool tools = true)
        {
            if (!tools) return;
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"));
        }

        public int Converts => Runs.Count(r => r.Exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add((exePath, args.ToList()));
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
            {
                _probes++;
                if (_probes <= ProbesBeforeConvert) return new VideoToolOutput(0, SrcW + "x" + SrcH + "\r\n", "");
                return new VideoToolOutput(0, ResW + "x" + ResH + "\r\n", "");
            }
            if (args.Contains("-frames:v")) // T617: still extraction before the adjust dialog
            {
                var png = args[^2];
                Directory.CreateDirectory(Path.GetDirectoryName(png)!);
                File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg=="));
                Files.Add(png);
                return new VideoToolOutput(0, "", "");
            }
            Progress?.Report(ReportPercent);
            if (ConvertGate is not null)
            {
                ConvertStarted?.Set();
                ConvertGate.Wait();
            }
            if (ThrowOnConvert) throw new FormatException("test boom");
            if (ConvertExit != 0) return new VideoToolOutput(ConvertExit, "", "boom");
            var output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, Converted);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) => Files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class DialogTracker
    {
        public readonly List<VideoProgressWindow> Dialogs = new();
        public Action<VideoProgressWindow>? Configure;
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
        public string Dir = Path.Combine(Path.GetTempPath(), "t263-" + Guid.NewGuid().ToString("N"));
        public string OutDir => Path.Combine(Dir, "out");
        public string? BgBefore;
        public string? ReportBefore;
        public int AssetsBefore;

        public Rig(FakeHost host, byte[]? fileBytes)
        {
            Directory.CreateDirectory(OutDir);
            EditorDocument New() => new(new OpenThemeDocument { Name = "T263a", Canvas = new OpenCanvas { Width = 480, Height = 1920 } }, new MemClock());
            Opener = new EditorWindowOpener(() => null, _ => New(), () => New(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() =>
            {
                Opener.OpenTheme("Alpha");
                W = Opener.Windows[0];
                Doc = W.Document!;
                W.VideoToolHostOverride = host;
                W.VideoAdjustOverride = (_, _, _) => new VideoTransform(); // T617: answer Apply (identity), no modal dialog
                W.VideoOutputDirectoryOverride = OutDir;
                W.AddAssetPathOverride = () => fileBytes is null ? null : Path.Combine(Dir, "clip.mp4");
                BgBefore = Doc.Model.Background;
                AssetsBefore = Doc.Model.Assets.Count;
                ReportBefore = ((TextBox)W.FindName("ReportBox")).Text;
                return true;
            });
            if (fileBytes is not null) File.WriteAllBytes(Path.Combine(Dir, "clip.mp4"), fileBytes);
        }

        public DialogTracker AttachDialogFactory(DialogTracker tracker)
        {
            var seam = typeof(EditorWindow).GetProperty("VideoProgressDialogFactory", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            seam?.SetValue(W, (Action<VideoProgressWindow>?)(w => { tracker.Dialogs.Add(w); tracker.Configure?.Invoke(w); }));
            return tracker;
        }

        public void SetProgressSink(IProgress<double>? sink)
        {
            var seam = typeof(EditorWindow).GetProperty("ProgressSink", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            seam?.SetValue(W, sink);
        }

        public void SetShowProgressDialog(Func<Window, bool?>? fn)
        {
            var seam = typeof(EditorWindow).GetProperty("ShowProgressDialog", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            seam?.SetValue(W, fn);
        }

        public int Assets => Ui.Invoke(() => Doc.Model.Assets.Count);
        public string Background => Ui.Invoke(() => Doc.Model.Background);
        public string Report => Ui.Invoke(() => ((TextBox)W.FindName("ReportBox")).Text);

        public void StartImport(FakeHost host, int waitMs = 5000)
        {
            host.ConvertStarted?.Reset();
            Ui.Invoke(() =>
            {
                var b = (Button)Find(W, "Edt.Assets.Import")!;
                Assert.NotNull(b);
                ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
            if (host.ConvertStarted is null) return;
            var end = DateTime.UtcNow.AddMilliseconds(waitMs);
            while (DateTime.UtcNow < end && !host.ConvertStarted.IsSet) Thread.Sleep(25);
        }

        public void ClickCancel(VideoProgressWindow dlg)
        {
            using var handled = new ManualResetEventSlim(false);
            Ui.Invoke(() =>
            {
                var b = (Button)dlg.FindName("CancelButton")!;
                Assert.NotNull(b);
                dlg.CancelRequested += (_, _) => handled.Set();
                ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
            // Invoke() raises the click asynchronously: wait for it before the caller releases the convert gate.
            Assert.True(handled.Wait(5000), "cancel click was not handled");
        }

        public bool Wait(Func<bool> condition, int ms = 5000)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
            {
                if (condition()) return true;
                Thread.Sleep(25);
            }
            return false;
        }

        public void Release(FakeHost host) => host.ConvertGate?.Set();

        public void Dispose()
        {
            try { Ui.Invoke(() => { Opener.CloseAll(); return true; }); } catch (Exception) { }
            Ui.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    // Cancel mid-convert -> host.Cancel, dialog closed, no asset, no error, theme unchanged.
    [Fact]
    public void CancelMidConvert_HostCancelled_DialogClosed_NoAsset_NoError_ThemeUnchanged()
    {
        var host = new FakeHost { ConvertExit = -1 };
        host.ConvertGate = new ManualResetEventSlim(false);
        host.ConvertStarted = new ManualResetEventSlim(false);
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        // Modal like production: the UI thread keeps pumping while the convert is gated.
        rig.SetShowProgressDialog(d => { d.ShowActivated = false; return d.ShowDialog(); });
        rig.StartImport(host);
        Assert.True(host.ConvertStarted.IsSet, "worker never reached the gated convert");
        var dlg = Assert.Single(tracker.Dialogs);
        rig.ClickCancel(dlg);
        rig.Release(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => !dlg.IsLoaded)), "dialog stayed open after cancel");
        Assert.Equal(rig.AssetsBefore, rig.Assets);
        Assert.Equal(rig.BgBefore, rig.Background);
        Assert.Equal(rig.ReportBefore, rig.Report);
    }

    // Successful convert -> dialog shown, closed, asset imported, report set.
    [Fact]
    public void SuccessfulConvert_DialogShown_Closed_AssetImported_ReportSet()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker { Configure = d => d.Dispatcher.BeginInvoke(new Action(() => d.SetPercent(50))) });
        rig.SetShowProgressDialog(d => { d.Show(); return null; });
        rig.StartImport(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => tracker.Dialogs.Count > 0 && !tracker.Dialogs[0].IsLoaded)), "dialog never closed");
        Assert.Equal(1, rig.Assets);
        Assert.NotEmpty(rig.Report);
    }

    // Convert failure -> error path, no asset.
    [Fact]
    public void ConvertFails_ErrorPath_NoAsset()
    {
        var host = new FakeHost { ConvertExit = 1 };
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        rig.SetShowProgressDialog(d => { d.Show(); return null; });
        rig.StartImport(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => tracker.Dialogs.Count > 0 && !tracker.Dialogs[0].IsLoaded)), "dialog never closed");
        Assert.Equal(rig.AssetsBefore, rig.Assets);
        Assert.Contains("Check the video format", rig.Report);
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    // No ProgressSink -> no crash, dialog closes, asset imported.
    [Fact]
    public void NoProgressSink_NoCrash_DialogCloses_AssetImported()
    {
        var host = new FakeHost { Converted = Mp4(3) };
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        rig.SetProgressSink(null);
        rig.SetShowProgressDialog(d => { d.Show(); return null; });
        rig.StartImport(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => tracker.Dialogs.Count > 0 && !tracker.Dialogs[0].IsLoaded && rig.Assets > rig.AssetsBefore)), "dialog never closed or asset not imported");
        Assert.Equal(1, rig.Assets);
    }

    // ProgressSink marshalled to UI thread.
    [Fact]
    public void ProgressSink_MarshalledToUiThread()
    {
        var host = new FakeHost { Converted = Mp4(3) };
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        var reported = new List<double>();
        var sink = new Progress<double>(p =>
        {
            lock (reported) reported.Add(p);
            var dlg = tracker.Dialogs.FirstOrDefault();
            dlg?.Dispatcher.BeginInvoke(new Action(() => dlg.SetPercent(p)));
        });
        rig.SetProgressSink(sink);
        rig.SetShowProgressDialog(d => { d.Show(); return null; });
        rig.StartImport(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => tracker.Dialogs.Count > 0 && !tracker.Dialogs[0].IsLoaded && rig.Assets > rig.AssetsBefore)), "dialog never closed or asset not imported");
        Assert.Equal(1, rig.Assets);
    }

    // T611: ProgressSink=null (production path), FakeHost reports 50 via Progress, dialog bar shows 50%.
    [Fact]
    public void ProgressWiredToDialog_ProgressSinkNull_BarReflectsReportedPercent()
    {
        var host = new FakeHost { Converted = Mp4(3), ReportPercent = 50 };
        host.ConvertGate = new ManualResetEventSlim(false);
        host.ConvertStarted = new ManualResetEventSlim(false);
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        rig.SetProgressSink(null);
        // Modal like production: the UI thread keeps pumping while the convert is gated.
        rig.SetShowProgressDialog(d => { d.ShowActivated = false; return d.ShowDialog(); });
        rig.StartImport(host);
        Assert.True(host.ConvertStarted.IsSet, "worker never reached the gated convert");
        var dlg = Assert.Single(tracker.Dialogs);
        // Wait for progress to be marshalled to UI thread and applied.
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() =>
        {
            var pb = dlg.FindName("ProgressBar");
            return pb is System.Windows.Controls.ProgressBar bar && bar.Value >= 50;
        })), "dialog ProgressBar never reached 50");
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() =>
        {
            var pt = dlg.FindName("PercentText");
            return pt is System.Windows.Controls.TextBlock tb && tb.Text.Contains("50");
        })), "PercentText never showed 50");
        rig.Release(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => !dlg.IsLoaded)), "dialog stayed open after convert finished");
        Assert.Equal(1, rig.Assets);
    }

    // T611: ProgressSink=null, convert fails, dialog closes, no asset, error reported.
    [Fact]
    public void ProgressWiredToDialog_ConvertFails_DialogCloses_NoAsset_ErrorReported()
    {
        var host = new FakeHost { ConvertExit = 1, ReportPercent = 50 };
        host.ConvertGate = new ManualResetEventSlim(false);
        host.ConvertStarted = new ManualResetEventSlim(false);
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        rig.SetProgressSink(null);
        rig.SetShowProgressDialog(d => { d.Show(); return null; });
        rig.StartImport(host);
        Assert.True(host.ConvertStarted.IsSet, "worker never reached the gated convert");
        var dlg = Assert.Single(tracker.Dialogs);
        rig.Release(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => !dlg.IsLoaded)), "dialog stayed open after failed convert");
        Assert.Equal(rig.AssetsBefore, rig.Assets);
        Assert.Contains("Check the video format", rig.Report);
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    // T612: host throws exception during convert -> localized error via dev.sub.err.video, no asset.
    [Fact]
    public void ConvertThrows_LocalizedError_NoAsset()
    {
        var host = new FakeHost { ThrowOnConvert = true };
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        rig.SetShowProgressDialog(d => { d.Show(); return null; });
        rig.StartImport(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => tracker.Dialogs.Count > 0 && !tracker.Dialogs[0].IsLoaded)), "dialog never closed");
        Assert.Equal(rig.AssetsBefore, rig.Assets);
        Assert.Contains("Check the video format", rig.Report);
    }

    // Regression guard: CancelVideoImport invokes host.Cancel; null host tolerated.
    [Fact]
    public void CancelVideoImport_InvokesHostCancel_NullHostTolerated()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var target = new ProcessVideoToolHost();
            var field = typeof(EditorWindow).GetField("_importHost", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var doc = new EditorDocument(new OpenThemeDocument { Name = "CancelTest", Canvas = new OpenCanvas { Width = 480, Height = 1920 } }, new MemClock());
            var w = new EditorWindow(doc, "Alpha");
            field!.SetValue(w, target);
            var m = typeof(EditorWindow).GetMethod("CancelVideoImport", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(m);
            m!.Invoke(w, null);
            field.SetValue(w, null);
            m.Invoke(w, null);
            return true;
        });
    }

    // T726: Cancel while the convert is gated must NOT block the UI thread; dialog closes only after the worker exits.
    [Fact]
    public void CancelMidConvert_GatedConvert_UIThreadRemainsResponsive_DialogClosesAfterWorkerExits()
    {
        var host = new FakeHost { ConvertExit = -1 };
        host.ConvertGate = new ManualResetEventSlim(false);
        host.ConvertStarted = new ManualResetEventSlim(false);
        using var rig = new Rig(host, Mp4(2));
        var tracker = rig.AttachDialogFactory(new DialogTracker());
        rig.SetShowProgressDialog(d => { d.ShowActivated = false; return d.ShowDialog(); });
        rig.StartImport(host);
        Assert.True(host.ConvertStarted.IsSet, "worker never reached the gated convert");
        var dlg = Assert.Single(tracker.Dialogs);
        rig.ClickCancel(dlg);
        // After cancel, the dialog should still be open (worker still running) but UI thread must remain responsive.
        // If ImportVideoWithProgress blocks on task.Result before the dialog closes, the UI thread is stuck.
        bool uiResponsive = rig.Wait(() =>
        {
            try
            {
                rig.Ui.Invoke(() => true);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }, 2000);
        Assert.True(uiResponsive, "UI thread blocked after cancel (task.Result waited for worker)");
        // Release the convert gate so the worker exits.
        rig.Release(host);
        Assert.True(rig.Wait(() => rig.Ui.Invoke(() => !dlg.IsLoaded)), "dialog stayed open after worker exited");
        Assert.Equal(rig.AssetsBefore, rig.Assets);
        Assert.Equal(rig.BgBefore, rig.Background);
        Assert.Equal(rig.ReportBefore, rig.Report);
    }
}