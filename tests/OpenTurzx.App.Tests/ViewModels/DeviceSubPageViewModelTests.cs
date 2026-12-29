// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.App.Tests;

// S20 device sub-page ViewModel. Fakes only: no real device I/O.
public class DeviceSubPageViewModelTests
{
    private const string Id = "dev-1";
    private const long Mb = 1024 * 1024;

    private sealed class FakeOps : IDeviceFileOps
    {
        public DeviceStorage? Storage { get; set; }
        public IReadOnlyList<string> Listing { get; set; } = Array.Empty<string>();
        public bool PlayOk { get; set; } = true;
        public bool Supported { get; set; } = true;
        public bool UploadOk { get; set; } = true;
        public bool Throw { get; set; }
        public Action<string>? OnUpload { get; set; }
        public bool IsSupported(string id) => Supported;
        public List<string> Calls { get; } = new();
        public Task<DeviceStorage?> ReadStorageAsync(string id) { Calls.Add("storage"); return Task.FromResult(Storage); }
        public Task<IReadOnlyList<string>> ListAsync(string id, string root) { Calls.Add("list:" + root); return Task.FromResult(Listing); }
        public Task<bool> UploadAsync(string id, string root, string localPath)
        {
            Calls.Add("upload:" + root + localPath);
            OnUpload?.Invoke(localPath);
            if (Throw) throw new System.IO.IOException("fake upload failure");
            return Task.FromResult(UploadOk);
        }
        public Task<bool> DeleteAsync(string id, string root, string name) { Calls.Add("delete:" + root + name); return Task.FromResult(true); }
        public Action? OnPlay { get; set; }
        public Task<bool> PlayAsync(string id, string root, string name) { OnPlay?.Invoke(); Calls.Add("play:" + root + name); return Task.FromResult(PlayOk); }
        public Task StopAsync(string id) { Calls.Add("stop"); return Task.CompletedTask; }
        public bool ClearOk { get; set; } = true;
        public Task<bool> ClearCacheAsync(string id) { Calls.Add("clear"); return Task.FromResult(ClearOk); }
    }

    private sealed class FakePicker : IDeviceFilePicker
    {
        public string? Path { get; set; }
        public Action? OnPick { get; set; }
        public string? PickUploadFile() { OnPick?.Invoke(); return Path; }
    }

    private sealed class FakeFitter : IImageFitter
    {
        public string? Result { get; set; } = @"C:\tmp\fit.png";
        public List<(string, int, int)> Calls { get; } = new();
        public string? FitToPanel(string localPath, int w, int h) { Calls.Add((localPath, w, h)); return Result; }
    }

    private sealed class Rig
    {
        public FakeOps Ops = new();
        public FakePicker Picker = new();
        public FakeLiveDeviceSink Sink = new();
        public FakeDialogService Dialogs = new();
        public FakeDeviceSettingsStore Store = new();
        public FakeDeviceSource Devices;
        public DeviceSubPageViewModel Vm;

        public Rig(DeviceStorage? storage = null, DeviceConnectionState state = DeviceConnectionState.Connected, bool supported = true, string name = "TURZX 88inch", IImageFitter? fitter = null, string? panelName = null, IVideoToolHost? videoHost = null)
        {
            Ops.Supported = supported;
            var info = new DeviceInfo(Id, name, state, 0, storage, PanelName: panelName);
            Devices = new FakeDeviceSource(info);
            Store.Seed(Id, new DeviceSettingsDto("n", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
            Vm = new DeviceSubPageViewModel(info, Devices, Store, Sink, Ops, Picker, Dialogs, fitter: fitter, videoHost: videoHost);
        }
    }

    private static readonly DeviceStorage Sample = new(100 * Mb, 40 * Mb, 0, 0, "chs_88inch.dev1_rom1.90");

    [Fact]
    public void UnsupportedLink_FileCommandsAndListDisabled()
    {
        var vm = new Rig(Sample, supported: false).Vm;
        Assert.False(vm.FileOpsEnabled);
        foreach (var c in new[] { vm.ReloadCommand, vm.UploadCommand, vm.DeleteCommand, vm.PlayCommand, vm.StopCommand, vm.RefreshStorageCommand })
            Assert.False(c.CanExecute(null));
        Assert.True(new Rig(Sample).Vm.ReloadCommand.CanExecute(null));
    }

    [Fact]
    public void Storage_Lines_FromDeviceInfo_MbFormat_SdZero()
    {
        var old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("cs");
        try
        {
            var vm = new Rig(Sample).Vm;
            Assert.Equal(7, vm.StorageLines.Count);
            Assert.EndsWith(":100,00MiB", vm.StorageLines[0]);
            Assert.EndsWith(":40,00MiB", vm.StorageLines[1]);
            Assert.EndsWith(":60,00MiB", vm.StorageLines[2]);
            Assert.EndsWith(":0,00MiB", vm.StorageLines[3]);
            Assert.Equal("chs_88inch.dev1_rom1.90", vm.StorageLines[6]);
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Storage_DeviceReportedFreeSpace_OverridesCalculatedFree()
    {
        var old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("cs");
        try
        {
            // InternalFree and SdFree are provided; free lines should use those values.
            var withFree = new DeviceStorage(100 * Mb, 40 * Mb, 50 * Mb, 10 * Mb, "rom.txt",
                InternalFree: 55 * Mb, SdFree: 35 * Mb);
            var vm = new Rig(withFree).Vm;
            Assert.Equal(7, vm.StorageLines.Count);
            // InternalFree = 55 MiB, not 100 - 40 = 60 MiB
            Assert.EndsWith(":55,00MiB", vm.StorageLines[2]);
            // SdFree = 35 MiB, not 50 - 10 = 40 MiB
            Assert.EndsWith(":35,00MiB", vm.StorageLines[5]);
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Storage_NoDeviceReportedFree_FallsBackToTotalMinusUsed()
    {
        var old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("cs");
        try
        {
            // No InternalFree or SdFree; free lines should be total minus used.
            var noFree = new DeviceStorage(100 * Mb, 40 * Mb, 50 * Mb, 10 * Mb, "rom.txt");
            var vm = new Rig(noFree).Vm;
            Assert.Equal(7, vm.StorageLines.Count);
            // InternalFree = 100 - 40 = 60 MiB
            Assert.EndsWith(":60,00MiB", vm.StorageLines[2]);
            // SdFree = 50 - 10 = 40 MiB
            Assert.EndsWith(":40,00MiB", vm.StorageLines[5]);
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Storage_BeforeFirstRefresh_ShowsPlaceholderOnly()
    {
        var vm = new Rig().Vm;
        Assert.Equal(new[] { "dev.sub.storage.placeholder" }, vm.StorageLines);
    }

    private static ConfirmRequest Notice(string errKey) =>
        new("Dlg.Notice", "dev.sub.folder.label", errKey, DialogButton.Ok);

    // Errors are pop-ups only: the last request is the OK notice and the status bar stays empty.
    private static void AssertNotice(Rig r, string errKey)
    {
        Assert.Equal(Notice(errKey), r.Dialogs.Requests[^1]);
        Assert.Null(r.Vm.StatusKey);
    }

    [Fact]
    public async Task RefreshStorage_Success_FillsLines_Failure_KeepsBoxAndShowsError()
    {
        var r = new Rig();
        r.Ops.Storage = Sample;
        await r.Vm.RefreshStorageAsync();
        Assert.Equal(7, r.Vm.StorageLines.Count);
        r.Ops.Storage = null;
        await r.Vm.RefreshStorageAsync();
        Assert.Equal(7, r.Vm.StorageLines.Count);
        AssertNotice(r, "dev.sub.err.path");
        Assert.True(r.Vm.ActionsEnabled);
    }

    [Fact]
    public async Task Restart_ConfirmDefaultNo_NoSendOnNo_RebootOnYes()
    {
        var r = new Rig();
        r.Dialogs.Answer = false;
        await r.Vm.RestartAsync();
        Assert.Equal(DialogButton.Cancel, Assert.Single(r.Dialogs.Requests).DefaultButton);
        Assert.Empty(r.Sink.Reboots);
        r.Dialogs.Answer = true;
        await r.Vm.RestartAsync();
        Assert.Equal(new[] { Id }, r.Sink.Reboots);
    }

    [Fact]
    public async Task ThemeRunning_WriteOpsAndRestartLocked_NothingSent()
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { "a.mp4" };
        await r.Vm.SelectRootAsync(0);
        r.Vm.SelectedFile = "a.mp4";
        r.Picker.Path = @"C:\tmp\b.mp4";
        r.Sink.Running = true;
        r.Ops.Calls.Clear();

        Assert.False(r.Vm.WriteOpsEnabled);
        Assert.False(r.Vm.RestartEnabled);
        foreach (var c in new[] { r.Vm.UploadCommand, r.Vm.DeleteCommand, r.Vm.PlayCommand, r.Vm.StopCommand, r.Vm.ClearCacheCommand, r.Vm.RestartCommand })
            Assert.False(c.CanExecute(null));

        await r.Vm.UploadAsync();
        await r.Vm.DeleteAsync();
        await r.Vm.PlayAsync();
        await r.Vm.StopAsync();
        await r.Vm.ClearCacheAsync();
        await r.Vm.RestartAsync();
        Assert.Empty(r.Ops.Calls);
        Assert.Empty(r.Sink.Reboots);
        Assert.Empty(r.Dialogs.Requests);
    }

    [Fact]
    public async Task ThemeRunning_ReadActionsAndSaveStayUsable()
    {
        var r = new Rig(Sample);
        r.Ops.Storage = Sample;
        r.Sink.Running = true;

        Assert.True(r.Vm.ActionsEnabled);
        Assert.True(r.Vm.FileOpsEnabled);
        foreach (var c in new[] { r.Vm.RefreshStorageCommand, r.Vm.ReloadCommand, r.Vm.SaveCommand })
            Assert.True(c.CanExecute(null));

        await r.Vm.RefreshStorageAsync();
        await r.Vm.SelectRootAsync(0);
        r.Vm.Save();
        Assert.Equal(new[] { "storage", @"list:internal\Video\" }, r.Ops.Calls);
        Assert.Equal("dev.sub.saved", r.Vm.StatusKey);
    }

    [Fact]
    public async Task ThemeStartsWhileDialogOpen_UploadDeleteClearCacheRestartSendNothing()
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { "a.mp4" };
        await r.Vm.SelectRootAsync(0);
        r.Vm.SelectedFile = "a.mp4";
        r.Ops.Calls.Clear();
        r.Dialogs.Answer = true;
        r.Picker.Path = @"C:\tmp\b.mp4";
        r.Picker.OnPick = () => r.Sink.Running = true;
        await r.Vm.UploadAsync();

        foreach (var action in new Func<Task>[] { r.Vm.DeleteAsync, r.Vm.ClearCacheAsync, r.Vm.RestartAsync })
        {
            r.Sink.Running = false;
            r.Dialogs.OnConfirm = () => r.Sink.Running = true;
            await action();
        }

        Assert.Equal(3, r.Dialogs.Requests.Count);
        Assert.Empty(r.Ops.Calls);
        Assert.Empty(r.Sink.Reboots);
    }

    [Fact]
    public void ActionsEnabledRaise_AlsoRaisesWriteOpsAndRestart()
    {
        var r = new Rig(Sample);
        var raised = new List<string?>();
        r.Vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        r.Vm.StopCommand.Execute(null);
        Assert.Equal(2, raised.Count(n => n == nameof(r.Vm.WriteOpsEnabled)));
        Assert.Equal(2, raised.Count(n => n == nameof(r.Vm.RestartEnabled)));
    }

    [Fact]
    public void UpdateRom_AlwaysDisabled()
    {
        Assert.False(new Rig(Sample).Vm.UpdateRomEnabled);
    }

    [Fact]
    public void Save_PersistsToStore_AndSendsPersistentConfig()
    {
        var r = new Rig();
        r.Vm.StartMode = 2;
        r.Vm.SleepMinutes = 4;
        r.Vm.AlbumFlip = true;
        r.Vm.Save();
        var saved = r.Store.Saves[^1].Settings;
        Assert.Equal((2, 4, 1), (saved.StartMode, saved.SleepDelayMin, saved.Flip));
        Assert.Equal((Id, 50, 2, 1, 4), r.Sink.Persistent[^1]);
        Assert.Equal("dev.sub.saved", r.Vm.StatusKey);
    }

    [Fact]
    public void Save_SinkFails_ShowsSavedLocalStatus_StoreSavedOnce_NoDialog()
    {
        var r = new Rig();
        r.Sink.PersistentResult = false;
        r.Vm.Save();
        Assert.Single(r.Sink.Persistent);
        Assert.Single(r.Store.Saves);
        Assert.Equal("dev.sub.saved.local", r.Vm.StatusKey);
        Assert.Empty(r.Dialogs.Requests);
    }

    [Fact]
    public void Save_SinkFails_ReplacesPriorSaved_NextSuccessShowsItAgain()
    {
        var r = new Rig();
        r.Vm.Save();
        Assert.Equal("dev.sub.saved", r.Vm.StatusKey);
        r.Sink.PersistentResult = false;
        r.Vm.Save();
        Assert.Equal("dev.sub.saved.local", r.Vm.StatusKey);
        r.Sink.PersistentResult = true;
        r.Vm.Save();
        Assert.Equal("dev.sub.saved", r.Vm.StatusKey);
    }

    [Fact]
    public async Task Save_SinkFails_ReplacesPriorPlayedStatus()
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { "a.mp4" };
        await r.Vm.SelectRootAsync(0);
        r.Vm.SelectedFile = r.Vm.Files[0];
        await r.Vm.PlayAsync();
        Assert.NotNull(r.Vm.StatusKey);
        r.Sink.PersistentResult = false;
        r.Vm.Save();
        Assert.Equal("dev.sub.saved.local", r.Vm.StatusKey);
    }

    [Fact]
    public void Save_ActionsDisabled_NoOp()
    {
        var r = new Rig(Sample, DeviceConnectionState.Disconnected);
        Assert.False(r.Vm.ActionsEnabled);
        r.Vm.Save();
        Assert.Empty(r.Sink.Persistent);
        Assert.Empty(r.Store.Saves);
        Assert.Null(r.Vm.StatusKey);
    }

    [Fact]
    public void Roots_SdHiddenWhenSdTotalZero_ShownWhenPresent()
    {
        Assert.Equal(new[] { @"internal\Video\", @"internal\Image\" }, new Rig(Sample).Vm.Roots);
        var withSd = new Rig(new DeviceStorage(100 * Mb, 0, 50 * Mb, 0, "x")).Vm;
        Assert.Equal(new[] { @"internal\Video\", @"internal\Image\", @"Karta SD\Video\", @"Karta SD\Obrazky\" }, withSd.Roots);
    }

    [Fact]
    public async Task SelectRoot_ListsFilesInDeviceOrder_Reload_Works()
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { "b.mp4", "a.jpg" };
        await r.Vm.SelectRootAsync(0);
        Assert.Equal(new[] { "b.mp4", "a.jpg" }, r.Vm.Files);
        r.Ops.Listing = Array.Empty<string>();
        await r.Vm.ReloadAsync();
        Assert.Empty(r.Vm.Files);
        Assert.Equal(new[] { @"list:internal\Video\", @"list:internal\Video\" }, r.Ops.Calls);
    }

    [Fact]
    public async Task Reload_NoRoot_IsNoOp()
    {
        var r = new Rig(Sample);
        await r.Vm.ReloadAsync();
        Assert.Empty(r.Ops.Calls);
    }

    [Fact]
    public async Task Upload_NoRoot_Message_Bad_Name_Message_Good_Uploads()
    {
        var r = new Rig(Sample);
        r.Picker.Path = @"C:\x\a.mp4";
        await r.Vm.UploadAsync();
        AssertNotice(r, "dev.sub.err.noroot");
        await r.Vm.SelectRootAsync(0);
        r.Picker.Path = @"C:\x\a b.mp4";
        await r.Vm.UploadAsync();
        AssertNotice(r, "dev.sub.err.name");
        r.Picker.Path = @"C:\x\a.txt";
        await r.Vm.UploadAsync();
        Assert.DoesNotContain(r.Ops.Calls, c => c.StartsWith("upload"));
        r.Picker.Path = @"C:\x\a.mp4";
        await r.Vm.UploadAsync();
        Assert.Contains(r.Ops.Calls, c => c.StartsWith("upload:internal\\Video\\"));
    }

    [Fact]
    public async Task Upload_PickerCancelled_NoDialog_NoStatus()
    {
        var r = new Rig(Sample);
        await r.Vm.SelectRootAsync(0);
        r.Picker.Path = null;
        await r.Vm.UploadAsync();
        Assert.Empty(r.Dialogs.Requests);
        Assert.Null(r.Vm.StatusKey);
    }

    private static async Task<Rig> UploadWith(IImageFitter? fitter, string path, int root = 1, string name = "88inch")
    {
        var r = new Rig(Sample, name: name, fitter: fitter);
        await r.Vm.SelectRootAsync(root);
        r.Picker.Path = path;
        await r.Vm.UploadAsync();
        return r;
    }

    // T939: ffmpeg/ffprobe fake, no process is started.
    private sealed class FakeVideoHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Runs { get; } = new();
        public string? Output { get; private set; }
        public int ConvertExit { get; set; }
        public int SrcW { get; set; } = 320;
        public int SrcH { get; set; } = 240;
        public Action? OnConvert { get; set; }
        private int _probes;

        public FakeVideoHost(bool ffmpeg = true, bool ffprobe = true)
        {
            if (ffmpeg) Files.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
            if (ffprobe) Files.Add(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"));
        }

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add(exePath);
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return new VideoToolOutput(0, _probes++ == 0 ? SrcW + "x" + SrcH + "\r\n" : "480x1920\r\n", "");
            OnConvert?.Invoke();
            Output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(Output)!);
            File.WriteAllText(Output, "converted");
            return new VideoToolOutput(ConvertExit, "", ConvertExit == 0 ? "" : "boom");
        }

        // The runner looks for the tools through FileExists; PATH entries are not registered.
        public bool FileExists(string path) => Files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private static async Task WithPickedVideo(string fileName, Func<string, Task> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "OpenTurzx", "video-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var picked = Path.Combine(dir, fileName);
            File.WriteAllText(picked, "picked");
            await test(picked);
            Assert.True(File.Exists(picked), "picked file must never be deleted");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static async Task<Rig> VideoRig(IVideoToolHost? host, string picked, string name = "88inch", IImageFitter? fitter = null)
    {
        var r = new Rig(Sample, name: name, fitter: fitter, videoHost: host);
        await r.Vm.SelectRootAsync(0);
        r.Picker.Path = picked;
        return r;
    }

    private static string UploadedPath(Rig r) =>
        Assert.Single(r.Ops.Calls, c => c.StartsWith("upload:", StringComparison.Ordinal))[("upload:" + @"internal\Video\").Length..];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Upload_Video_Converted_KeepsName_TempRemoved(bool uploadOk) => WithPickedVideo("clip.mp4", async picked =>
    {
        var host = new FakeVideoHost();
        var r = await VideoRig(host, picked);
        r.Ops.UploadOk = uploadOk;
        string? sent = null;
        r.Ops.OnUpload = p => sent = File.ReadAllText(p);

        await r.Vm.UploadAsync();

        var file = UploadedPath(r);
        Assert.NotEqual(picked, file);
        Assert.Equal("clip.mp4", Path.GetFileName(file));
        Assert.Equal("converted", sent);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(Path.GetDirectoryName(file)));
        Assert.True(r.Vm.ActionsEnabled);
        if (!uploadOk) AssertNotice(r, "dev.sub.err.upload");
        else Assert.Empty(r.Dialogs.Requests);
    });

    [Theory]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    public Task Upload_Video_ConversionFails_NothingSent_TempRemoved(bool ffmpeg, bool ffprobe, int exit) => WithPickedVideo("clip.mp4", async picked =>
    {
        var host = new FakeVideoHost(ffmpeg, ffprobe) { ConvertExit = exit };
        var r = await VideoRig(host, picked);

        await r.Vm.UploadAsync();

        Assert.DoesNotContain(r.Ops.Calls, c => c.StartsWith("upload:", StringComparison.Ordinal));
        AssertNotice(r, "dev.sub.err.upload");
        Assert.True(r.Vm.ActionsEnabled);
        Assert.True(r.Vm.FileOpsEnabled);
        if (exit != 0) Assert.False(Directory.Exists(Path.GetDirectoryName(host.Output)));
    });

    [Fact]
    public Task Upload_Video_AlreadyPanelSize_SendsPickedFile() => WithPickedVideo("clip.mp4", async picked =>
    {
        var host = new FakeVideoHost { SrcW = 480, SrcH = 1920 };
        var r = await VideoRig(host, picked);

        await r.Vm.UploadAsync();

        Assert.Equal(picked, UploadedPath(r));
        Assert.NotEmpty(host.Runs);
        Assert.Null(host.Output);
    });

    [Fact]
    public Task Upload_Video_UnknownPanel_SentUnchanged_NoRunner() => WithPickedVideo("clip.mp4", async picked =>
    {
        var host = new FakeVideoHost();
        var r = await VideoRig(host, picked, name: "TURZX 88inch");

        await r.Vm.UploadAsync();

        Assert.Equal(picked, UploadedPath(r));
        Assert.Empty(host.Runs);
    });

    [Fact]
    public Task Upload_Image_WithVideoHost_UsesFitterOnly() => WithPickedVideo("pic.png", async picked =>
    {
        var host = new FakeVideoHost();
        var fitter = new FakeFitter { Result = picked };
        var r = await VideoRig(host, picked, fitter: fitter);

        await r.Vm.UploadAsync();

        Assert.Equal((picked, 480, 1920), Assert.Single(fitter.Calls));
        Assert.Empty(host.Runs);
    });

    [Fact]
    public Task Upload_Video_ConversionDoesNotBlockCaller_StaysBusy() => WithPickedVideo("clip.mp4", async picked =>
    {
        using var gate = new ManualResetEventSlim();
        var host = new FakeVideoHost { OnConvert = () => gate.Wait(TimeSpan.FromSeconds(5)) };
        var r = await VideoRig(host, picked);

        var upload = r.Vm.UploadAsync();

        Assert.False(upload.IsCompleted);
        Assert.False(r.Vm.ActionsEnabled);
        gate.Set();
        await upload;
        Assert.True(r.Vm.ActionsEnabled);
    });

    // T886: a fitter fake that returns a resized copy in its own folder, like the production fitter does.
    private sealed class CopyFitter : IImageFitter
    {
        private readonly string _dir;
        public string Source { get; }
        public string Copy { get; }
        public string? Result { get; set; }

        public CopyFitter(string dir, string source)
        {
            _dir = dir;
            Source = source;
            Copy = Path.Combine(dir, Path.GetFileName(source));
            Result = Copy;
        }

        public string? FitToPanel(string localPath, int w, int h) => Result;
    }

    [Fact]
    public async Task Upload_FittedCopy_DeletedAfterSuccess_AndAfterFailedUpload_PickedFileNeverTouched()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OpenTurzx", "fit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var picked = Path.Combine(dir, "picked.png");
            File.WriteAllText(picked, "picked");

            var fitter = new CopyFitter(Path.Combine(dir, "fit"), picked);
            Directory.CreateDirectory(Path.GetDirectoryName(fitter.Copy)!);
            File.WriteAllText(fitter.Copy, "copy");

            var r = new Rig(Sample, name: "88inch", fitter: fitter);
            await r.Vm.SelectRootAsync(1);
            r.Picker.Path = picked;
            await r.Vm.UploadAsync();

            Assert.False(File.Exists(fitter.Copy), "copy must be gone after success");
            Assert.False(Directory.Exists(Path.GetDirectoryName(fitter.Copy)), "copy folder must be gone after success");
            Assert.True(File.Exists(picked), "picked file must never be deleted");

            fitter.Result = null; // failed upload
            await r.Vm.UploadAsync();
            Assert.False(File.Exists(fitter.Copy), "copy must be gone after failure");
            Assert.False(Directory.Exists(Path.GetDirectoryName(fitter.Copy)), "copy folder must be gone after failure");
            Assert.True(File.Exists(picked), "picked file must never be deleted");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Upload_FittedCopy_ReturnsOriginalPath_FileStays()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OpenTurzx", "fit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var picked = Path.Combine(dir, "picked.png");
            File.WriteAllText(picked, "picked");

            var fitter = new CopyFitter(dir, picked) { Result = picked };
            var r = new Rig(Sample, name: "88inch", fitter: fitter);
            await r.Vm.SelectRootAsync(1);
            r.Picker.Path = picked;
            await r.Vm.UploadAsync();

            Assert.True(File.Exists(picked), "original path must stay");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Upload_OversizedImage_FittedToPanelSize_FittedFileSent()
    {
        var fitter = new FakeFitter();
        var r = await UploadWith(fitter, @"C:\x\big.PNG");
        Assert.Equal(new[] { (@"C:\x\big.PNG", 480, 1920) }, fitter.Calls);
        Assert.Equal(new[] { @"upload:internal\Image\C:\tmp\fit.png" }, r.Ops.Calls.Where(c => c.StartsWith("upload")));
    }

    [Fact]
    public async Task Upload_UnknownExtension_FormatMessage_NothingSent()
    {
        var fitter = new FakeFitter();
        var r = await UploadWith(fitter, @"C:\x\a.zip");
        AssertNotice(r, "dev.sub.err.format");
        Assert.Equal(new[] { @"list:internal\Image\" }, r.Ops.Calls);
        Assert.Empty(fitter.Calls);
    }

    [Fact]
    public async Task Upload_FitFails_StatusErrUpload_NothingSent_BusyReset()
    {
        var r = await UploadWith(new FakeFitter { Result = null }, @"C:\x\big.png");
        AssertNotice(r, "dev.sub.err.upload");
        Assert.Equal(new[] { @"list:internal\Image\" }, r.Ops.Calls);
        Assert.True(r.Vm.ActionsEnabled);
    }

    [Theory]
    [InlineData(false, "88inch", "a.png")]
    [InlineData(true, "TURZX 88inch", "a.png")]
    [InlineData(true, "88inch", "a.mp4")]
    public async Task Upload_NoFitNeededOrPossible_OriginalSent(bool withFitter, string name, string file)
    {
        var fitter = new FakeFitter();
        var path = @"C:\x\" + file;
        var r = await UploadWith(withFitter ? fitter : null, path, name: name);
        Assert.Empty(fitter.Calls);
        Assert.Contains(@"upload:internal\Image\" + path, r.Ops.Calls);
    }

    [Fact]
    public async Task Delete_NeedsSelection_ConfirmCountDefaultNo_DeletesOnYes()
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { "a.mp4" };
        await r.Vm.SelectRootAsync(0);
        await r.Vm.DeleteAsync();
        Assert.Empty(r.Dialogs.Requests);
        r.Vm.SelectedFile = "a.mp4";
        r.Dialogs.Answer = false;
        await r.Vm.DeleteAsync();
        var req = Assert.Single(r.Dialogs.Requests);
        Assert.Equal(DialogButton.Cancel, req.DefaultButton);
        Assert.EndsWith(":1", req.Message);
        Assert.DoesNotContain(r.Ops.Calls, c => c.StartsWith("delete"));
        r.Dialogs.Answer = true;
        await r.Vm.DeleteAsync();
        Assert.Contains(r.Ops.Calls, c => c == @"delete:internal\Video\a.mp4");
    }

    [Theory]
    [InlineData("a.mp4", true, null)]
    [InlineData("a.mp4", false, "dev.sub.err.video")]
    [InlineData("a.png", false, "dev.sub.err.image")]
    [InlineData("a.zip", true, "dev.sub.err.format")]
    public async Task Play_ByExtension(string file, bool ok, string? errKey)
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { file };
        r.Ops.PlayOk = ok;
        await r.Vm.SelectRootAsync(0);
        r.Vm.SelectedFile = file;
        await r.Vm.PlayAsync();
        if (errKey is null)
        {
            Assert.Equal("dev.sub.played", r.Vm.StatusKey);
            Assert.Empty(r.Dialogs.Requests);
        }
        else AssertNotice(r, errKey);
        Assert.Equal(errKey != "dev.sub.err.format", r.Ops.Calls.Contains(@"play:internal\Video\" + file));
    }

    [Theory]
    [InlineData("a.mp4")]
    [InlineData("a.png")]
    public async Task Play_SerialConfigSave_SendsStoredBrightnessBeforePlay(string file)
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { file };
        await r.Vm.SelectRootAsync(0);
        r.Vm.SelectedFile = file;
        // Saved after the page was built, so the value the page loaded earlier is stale.
        r.Store.Save(Id, r.Store.Load(Id) with { Brightness = 73 });
        var sentBeforePlay = new List<(string, int)>();
        r.Ops.OnPlay = () => sentBeforePlay.AddRange(r.Sink.Brightness);
        await r.Vm.PlayAsync();
        Assert.Equal(new[] { (Id, 73) }, sentBeforePlay);
        Assert.Equal(new[] { (Id, 73) }, r.Sink.Brightness);
    }

    [Fact]
    public async Task Play_SerialConfigSave_NoBrightnessWhenNothingIsPlayed()
    {
        var r = new Rig(Sample);
        r.Ops.Listing = new[] { "a.zip", "a.mp4" };
        await r.Vm.SelectRootAsync(0);
        await r.Vm.PlayAsync(); // no selection
        r.Vm.SelectedFile = "a.zip";
        await r.Vm.PlayAsync(); // unsupported extension
        r.Vm.SelectedFile = "a.mp4";
        r.Devices.Update(new DeviceInfo(Id, "TURZX 88inch", DeviceConnectionState.Disconnected, 0));
        await r.Vm.PlayAsync(); // actions disabled
        Assert.Empty(r.Sink.Brightness);
    }

    [Fact]
    public async Task Stop_CallsOps()
    {
        var r = new Rig(Sample);
        await r.Vm.StopAsync();
        Assert.Equal(new[] { "stop" }, r.Ops.Calls);
    }

    [Fact]
    public void NoDevice_ActionsDisabled_AndDisconnectRaisesReturn()
    {
        Assert.False(new Rig(null, DeviceConnectionState.Disconnected).Vm.ActionsEnabled);
        var r = new Rig(Sample);
        var returned = 0;
        r.Vm.ReturnRequested += (_, _) => returned++;
        Assert.True(r.Vm.ActionsEnabled);
        r.Devices.Update(new DeviceInfo(Id, "TURZX 88inch", DeviceConnectionState.Disconnected, 0));
        Assert.Equal(1, returned);
        Assert.False(r.Vm.ActionsEnabled);
        Assert.Empty(r.Dialogs.Requests);
    }

    [Fact]
    public void RunningTheme_DoesNotDisable_StartModeNoteAlwaysVisible()
    {
        var vm = new Rig(Sample).Vm;
        Assert.True(vm.ActionsEnabled);
        Assert.True(vm.StartModeNoteVisible);
    }

    [Fact]
    public async Task Upload_OpsReturnsFalse_StatusErrUpload_NoReload_BusyReset()
    {
        var r = new Rig(Sample);
        r.Ops.UploadOk = false;
        await r.Vm.SelectRootAsync(0);
        r.Picker.Path = @"C:\x\a.mp4";
        await r.Vm.UploadAsync();
        AssertNotice(r, "dev.sub.err.upload");
        Assert.Equal(new[] { @"list:internal\Video\", @"upload:internal\Video\C:\x\a.mp4" }, r.Ops.Calls);
        Assert.True(r.Vm.ActionsEnabled);
        Assert.True(r.Vm.FileOpsEnabled);
    }

    [Fact]
    public async Task Upload_OpsThrows_StatusErrUpload_BusyReset()
    {
        var r = new Rig(Sample);
        r.Ops.Throw = true;
        await r.Vm.SelectRootAsync(0);
        r.Picker.Path = @"C:\x\a.mp4";
        await r.Vm.UploadAsync();
        AssertNotice(r, "dev.sub.err.upload");
        Assert.Equal(new[] { @"list:internal\Video\", @"upload:internal\Video\C:\x\a.mp4" }, r.Ops.Calls);
        Assert.True(r.Vm.ActionsEnabled);
        Assert.True(r.Vm.FileOpsEnabled);
    }

    [Fact]
    public async Task ListVm_CreatedSubPage_UsesWiredFileOps_NotNullFallback()
    {
        var info = new DeviceInfo(Id, "TURZX 88inch", DeviceConnectionState.Connected, 0, Sample);
        var store = new FakeDeviceSettingsStore();
        store.Seed(Id, new DeviceSettingsDto("n", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
        var ops = new FakeOps();
        var list = new DeviceListViewModel(new FakeDeviceSource(info), new FakeDialogService(), store, new FakeLiveDeviceSink(), new FakeDebounceClock())
        {
            FileOps = ops,
        };
        list.Select(0);
        var sub = list.CreateSubPage(s => s);
        Assert.NotNull(sub);
        Assert.True(sub!.FileOpsEnabled);
        await sub.RefreshStorageAsync();
        Assert.Equal(new[] { "storage" }, ops.Calls);
    }

    [Fact]
    public async Task ListVm_CreatedSubPage_UsesWiredImageFitter()
    {
        var info = new DeviceInfo(Id, "88inch",DeviceConnectionState.Connected, 0, Sample);
        var store = new FakeDeviceSettingsStore();
        store.Seed(Id, new DeviceSettingsDto("n", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
        var ops = new FakeOps();
        var fitter = new FakeFitter();
        var list = new DeviceListViewModel(new FakeDeviceSource(info), new FakeDialogService(), store, new FakeLiveDeviceSink(), new FakeDebounceClock())
        {
            FileOps = ops,
            FilePicker = new FakePicker { Path = @"C:\x\big.PNG" },
            ImageFitter = fitter,
        };
        list.Select(0);
        var sub = list.CreateSubPage(s => s);
        Assert.NotNull(sub);
        await sub!.SelectRootAsync(1);
        await sub.UploadAsync();
        Assert.Equal(new[] { (@"C:\x\big.PNG", 480, 1920) }, fitter.Calls);
        Assert.Equal(new[] { @"upload:internal\Image\C:\tmp\fit.png" }, ops.Calls.Where(c => c.StartsWith("upload")));
    }

    private sealed class FakeThemeLists : IDeviceThemeLists
    {
        public DeviceThemeList? List { get; set; }
        public List<string> Remembered { get; } = new();
        public DeviceThemeList? Get(string deviceId) => List;
        public void Remember(string deviceId, string themeKey) => Remembered.Add(deviceId + ":" + themeKey);
    }

    private static DeviceSubPageViewModel Named(Rig r, string name, IDeviceThemeLists? lists = null) =>
        new(new DeviceInfo(Id, name, DeviceConnectionState.Connected, 0, Sample), r.Devices, r.Store, r.Sink, r.Ops, r.Picker, r.Dialogs, themeLists: lists);

    [Fact]
    public async Task ClearCache_ConfirmDefaultCancel_NoCallOnNo_OneCallOnYes()
    {
        var r = new Rig(Sample);
        Assert.True(r.Vm.ClearCacheVisible);
        Assert.True(r.Vm.ClearCacheCommand.CanExecute(null));
        await r.Vm.ClearCacheAsync();
        Assert.Equal(DialogButton.Cancel, Assert.Single(r.Dialogs.Requests).DefaultButton);
        Assert.Empty(r.Ops.Calls);
        Assert.Null(r.Vm.StatusKey);
        r.Dialogs.Answer = true;
        await r.Vm.ClearCacheAsync();
        Assert.Equal(new[] { "clear" }, r.Ops.Calls);
        Assert.Equal("dev.sub.saved", r.Vm.StatusKey);
        r.Ops.ClearOk = false;
        await r.Vm.ClearCacheAsync();
        Assert.Equal(Notice("dev.sub.err.path"), r.Dialogs.Requests[^1]);
        Assert.Single(r.Dialogs.Requests, q => q.DialogId == "Dlg.Notice");
        Assert.Equal("dev.sub.saved", r.Vm.StatusKey);
        Assert.True(r.Vm.ActionsEnabled);
    }

    [Fact]
    public async Task ClearCache_HiddenAndInert_WhenUnsupportedDetachedOr207()
    {
        foreach (var r in new[] { new Rig(Sample, supported: false), new Rig(Sample, DeviceConnectionState.Disconnected) })
        {
            r.Dialogs.Answer = true;
            Assert.False(r.Vm.ClearCacheCommand.CanExecute(null));
            await r.Vm.ClearCacheAsync();
            Assert.Empty(r.Ops.Calls);
        }
        var other = new Rig(Sample);
        other.Dialogs.Answer = true;
        var vm = Named(other, "TURZX 207");
        Assert.False(vm.ClearCacheVisible);
        await vm.ClearCacheAsync();
        Assert.Empty(other.Ops.Calls);
    }

    [Theory]
    [InlineData("TURZX 207", false)]
    [InlineData("Dev207", false)]
    [InlineData("TURZX 88inch", true)]
    [InlineData("TURZX 4.6in", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void FlipVisible_HiddenFor207Family(string? name, bool visible) =>
        Assert.Equal(visible, Named(new Rig(), name!).FlipVisible);

    [Fact]
    public void ThemeItems_FromDeviceList_SelectionRememberedAndApplied()
    {
        var r = new Rig();
        var items = new[] { new DeviceThemeItem("a", "A", 1, "1.A"), new DeviceThemeItem("b", "B", 2, "2.B") };
        var lists = new FakeThemeLists { List = new DeviceThemeList(items, "a") };
        var vm = Named(r, "TURZX 88inch", lists);
        Assert.Equal(items, vm.ThemeItems);
        Assert.Equal("a", vm.SelectedThemeKey);
        Assert.Empty(lists.Remembered);
        vm.SelectedThemeKey = "b";
        Assert.Equal("b", vm.SelectedThemeKey);
        Assert.Equal(new[] { Id + ":b" }, lists.Remembered);
        Assert.Equal((Id, (string?)"b"), Assert.Single(r.Sink.Themes));
    }

    [Fact]
    public void ThemeItems_WithoutList_EmptyAndSelectionIgnored()
    {
        var r = new Rig();
        var vm = r.Vm;
        Assert.Empty(vm.ThemeItems);
        vm.SelectedThemeKey = "b";
        Assert.Null(vm.SelectedThemeKey);
        Assert.Empty(r.Sink.Themes);
    }

    [Fact]
    public async Task Upload_PanelNameDiffersFromName_FittedToPanelSize()
    {
        var fitter = new FakeFitter();
        var r = new Rig(Sample, name: "Serial 1A86:5722", fitter: fitter, panelName: "88inch");
        await r.Vm.SelectRootAsync(1);
        r.Picker.Path = @"C:\x\big.png";
        await r.Vm.UploadAsync();
        Assert.Equal(new[] { (@"C:\x\big.png", 480, 1920) }, fitter.Calls);
    }

    [Fact]
    public async Task Upload_PanelNameArrivesLater_FittedToPanelSize()
    {
        var fitter = new FakeFitter();
        var r = new Rig(Sample, name: "Serial 1A86:5722", fitter: fitter);
        await r.Vm.SelectRootAsync(1);
        r.Picker.Path = @"C:\x\big.png";
        await r.Vm.UploadAsync();
        Assert.Empty(fitter.Calls);
        r.Devices.Update(new DeviceInfo(Id, "Serial 1A86:5722", DeviceConnectionState.Connected, 0, Sample, PanelName: "88inch"));
        await r.Vm.UploadAsync();
        Assert.Equal(new[] { (@"C:\x\big.png", 480, 1920) }, fitter.Calls);
    }

    [Fact]
    public void Panel207ArrivesLater_HidesClearCacheAndFlip()
    {
        var r = new Rig(Sample, name: "Serial 1A86:5722");
        var raised = new List<string?>();
        r.Vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.True(r.Vm.FlipVisible);
        r.Devices.Update(new DeviceInfo(Id, "Serial 1A86:5722", DeviceConnectionState.Connected, 0, Sample, PanelName: "207inch"));
        Assert.False(r.Vm.FlipVisible);
        Assert.False(r.Vm.ClearCacheVisible);
        Assert.Contains(nameof(r.Vm.FlipVisible), raised);
        Assert.Contains(nameof(r.Vm.ClearCacheVisible), raised);
    }
}

[Xunit.Collection("Views")]
public class DeviceSubPageViewModelTestsView
{
    [Fact]
    public void View_SavedThenSinkFails_StatusTextShowsSavedLocalOnly()
    {
        using var ui = new OpenTurzx.App.Tests.Views.UiSession();
        var texts = ui.Invoke(() =>
        {
            var info = new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0, null);
            var store = new FakeDeviceSettingsStore();
            store.Seed("dev-1", new DeviceSettingsDto("n", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
            var sink = new FakeLiveDeviceSink();
            var vm = new DeviceSubPageViewModel(info, new FakeDeviceSource(info), store, sink, new NoOps(), new NoPicker(), new FakeDialogService());
            var view = new OpenTurzx.App.Views.DeviceSubPageView { DataContext = vm };
            var status = (System.Windows.Controls.TextBlock)view.FindName("StatusText");
            vm.Save();
            var first = status.Text;
            sink.PersistentResult = false;
            vm.Save();
            return (first, second: status.Text);
        });
        Assert.NotEqual(string.Empty, texts.first);
        Assert.NotEqual(string.Empty, texts.second);
        Assert.NotEqual(texts.first, texts.second);
    }

    private sealed class NoPicker : IDeviceFilePicker
    {
        public string? PickUploadFile() => null;
    }

    private sealed class NoOps : IDeviceFileOps
    {
        public bool IsSupported(string id) => false;
        public Task<DeviceStorage?> ReadStorageAsync(string id) => Task.FromResult<DeviceStorage?>(null);
        public Task<IReadOnlyList<string>> ListAsync(string id, string root) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<bool> UploadAsync(string id, string root, string localPath) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, string root, string name) => Task.FromResult(false);
        public Task<bool> PlayAsync(string id, string root, string name) => Task.FromResult(false);
        public Task StopAsync(string id) => Task.CompletedTask;
        public Task<bool> ClearCacheAsync(string id) => Task.FromResult(false);
    }
}
