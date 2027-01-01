// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;
using Path = System.IO.Path;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Shell;

// The window and the check are real; every step that would touch the network, a process, the browser or the
// install folder is a fake that writes its name into a log.
[Collection("Views")]
public sealed class UpdateCoordinatorTests
{
    private const long MiB = 1048576;
    private const string Folder = @"X:\update-test\folder";
    private const string Notes = "Release text";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    // Longer than any wait in a test, so a blocked step never ends by itself before the test fails.
    private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(60);
    private static readonly string[] AllSteps =
        { "editor", "folder", "space", "download", "size", "unpack", "confirm", "event", "start", "wait", "editor", "exit" };

    [Fact]
    public async Task Open_DownloadsOnlyTheChangelog()
    {
        using var rig = new Rig();
        await rig.OpenAsync();

        Assert.Equal(new[] { "changelog" }, rig.Log);
        Assert.Equal("Version 0.2.1 is available", rig.TextOf("Heading"));
        Assert.Equal("Installed version: 0.2.0 · Download size: 201 MiB", rig.TextOf("Versions"));
        Assert.Equal("Neuigkeiten", rig.TextOf("Changelog"));
        Assert.Equal(UpdateChangelog.MaxBytes, rig.ChangelogLimit);
        Assert.False(File.Exists(rig.ChangelogPath));
    }

    [Theory]
    [InlineData(UpdateChangelog.MaxBytes + 1L, UpdateDownloadResult.Ok, false)]
    [InlineData(10L, UpdateDownloadResult.WrongDigest, true)]
    public async Task UnusableChangelog_ShowsTheReleaseText(long size, UpdateDownloadResult result, bool requested)
    {
        using var rig = new Rig();
        rig.Offer = rig.Offer with { Changelog = rig.Offer.Changelog! with { Size = size } };
        rig.ChangelogResult = result;
        await rig.OpenAsync();

        Assert.Equal(requested ? new[] { "changelog" } : Array.Empty<string>(), rig.Log);
        Assert.Equal(Notes, rig.TextOf("Changelog"));
    }

    [Fact]
    public async Task Update_RunsTheStepsInOrderAndExits()
    {
        using var rig = new Rig();
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilLogged("exit");

        Assert.Equal(AllSteps, rig.Log);
        Assert.Equal(4 * 201 * MiB, rig.NeededBytes);
        Assert.Equal(Path.Combine(Folder, "OpenTURZX-0.2.1-win-x64.zip"), rig.PackagePath);
        Assert.Equal(UpdateDownloader.MaxPackageBytes, rig.PackageLimit);
        Assert.Equal("0.2.1", rig.UnpackVersion);
        Assert.Empty(rig.OnUiThread);
    }

    [Fact]
    public async Task ClosingAfterTheExitHasStarted_KeepsTheUpdateFolder()
    {
        using var rig = new Rig { BlockedStep = "exit" };
        await rig.OpenAsync();
        rig.Click("ApplyButton");
        await rig.UntilLogged("exit");
        rig.Close();
        rig.Release();

        // A new click waits for the running update, so its window proves that the update is over.
        await rig.OpenAsync();
        Assert.DoesNotContain("remove", rig.Log);
        Assert.DoesNotContain("stop", rig.Log);
    }

    [Theory]
    [InlineData(UpdateDownloadResult.WrongDigest, "The downloaded file is damaged.")]
    [InlineData(UpdateDownloadResult.MissingDigest, "The downloaded file is damaged.")]
    [InlineData(UpdateDownloadResult.TooLarge, "The downloaded file is damaged.")]
    [InlineData(UpdateDownloadResult.Stalled, "The download failed.")]
    [InlineData(UpdateDownloadResult.Failed, "The download failed.")]
    [InlineData(UpdateDownloadResult.Cancelled, "The download failed.")]
    public async Task DownloadThatIsNotOk_RemovesTheFolderAndStartsNothing(UpdateDownloadResult result, string sentence)
    {
        using var rig = new Rig { PackageResult = result };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError(sentence);

        Assert.Equal(new[] { "editor", "folder", "space", "download", "remove" }, rig.Log);
    }

    [Theory]
    [InlineData(UpdateUnpackResult.BadPackage, "The downloaded file is damaged.")]
    [InlineData(UpdateUnpackResult.TooLarge, "The downloaded file is damaged.")]
    [InlineData(UpdateUnpackResult.MissingProgram, "The downloaded file is damaged.")]
    [InlineData(UpdateUnpackResult.WrongVersion, "A required runtime is missing, so the new version cannot start.")]
    [InlineData(UpdateUnpackResult.Failed, "The update could not be prepared.")]
    public async Task UnpackThatIsNotOk_RemovesTheFolderAndStartsNothing(UpdateUnpackResult result, string sentence)
    {
        using var rig = new Rig { UnpackResult = result };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError(sentence);

        Assert.Equal(new[] { "editor", "folder", "space", "download", "size", "unpack", "remove" }, rig.Log);
    }

    [Theory]
    [InlineData("space", new[] { "editor", "folder", "space", "remove" })]
    [InlineData("size", new[] { "editor", "folder", "space", "download", "size", "remove" })]
    public async Task TooLittleSpace_RemovesTheFolderAndShowsIt(string step, string[] log)
    {
        using var rig = new Rig { RefusedStep = step };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError("There is not enough free disk space.");

        Assert.Equal(log, rig.Log);
    }

    [Fact]
    public async Task OpenEditorBeforeTheUpdate_StopsBeforeAnythingIsCreated()
    {
        using var rig = new Rig { EditorAnswers = new(new[] { true }) };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError("Close the theme editor first.");

        Assert.Equal(new[] { "editor" }, rig.Log);
    }

    [Fact]
    public async Task EditorOpenedDuringTheUpdate_StopsTheApplierAndKeepsTheAppRunning()
    {
        using var rig = new Rig { EditorAnswers = new(new[] { false, true }) };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError("Close the theme editor first.");

        Assert.Equal(AllSteps.SkipLast(1).Concat(new[] { "stop", "remove" }), rig.Log);
    }

    [Fact]
    public async Task ApplierThatIsNotReadyInTime_IsStoppedAndTheAppKeepsRunning()
    {
        using var rig = new Rig(readyLimit: TimeSpan.FromMilliseconds(50)) { Ready = false };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError("The update could not be started.");

        Assert.Equal(AllSteps.SkipLast(2).Concat(new[] { "stop", "remove" }), rig.Log);
        Assert.Equal(1, rig.DisposedSignals);
        Assert.Equal(1, rig.DisposedProcesses);
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("space")]
    [InlineData("download")]
    [InlineData("size")]
    [InlineData("unpack")]
    [InlineData("confirm")]
    [InlineData("event")]
    [InlineData("start")]
    [InlineData("wait")]
    public async Task Cancel_InEveryPhase_RemovesTheFolderAndKeepsTheAppRunning(string phase)
    {
        using var rig = new Rig { BlockedStep = phase, Ready = phase != "wait" };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilLogged(phase);
        rig.Click("CancelButton");
        rig.Release();
        await rig.UntilLogged("remove");

        var started = phase is "start" or "wait";
        var expected = AllSteps.Take(Array.IndexOf(AllSteps, phase) + 1).Concat(started ? new[] { "stop", "remove" } : new[] { "remove" });
        Assert.Equal(expected, rig.Log);
        Assert.False(rig.IsShown);
    }

    [Fact]
    public async Task ClosingTheWindowDuringTheDownload_RemovesTheFolder()
    {
        using var rig = new Rig { BlockedStep = "download" };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilLogged("download");
        rig.Close();
        await rig.UntilLogged("remove");

        Assert.Equal(new[] { "editor", "folder", "space", "download", "remove" }, rig.Log);
    }

    [Fact]
    public async Task ClosingTheWindowDuringTheChangelog_EndsQuietly()
    {
        using var rig = new Rig { BlockedStep = "changelog" };
        var opening = rig.StartOpen();
        await rig.UntilLogged("changelog");
        rig.Click("CancelButton");
        await opening.WaitAsync(Limit);

        Assert.Equal(new[] { "changelog" }, rig.Log);
        Assert.False(rig.IsShown);
    }

    [Fact]
    public async Task DeclinedSettingsQuestion_CleansUpAndOffersAgain()
    {
        using var rig = new Rig { RefusedStep = "confirm" };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilLogged("remove");
        await rig.Until(() => rig.IsVisible("ApplyButton"));

        Assert.Equal(new[] { "editor", "folder", "space", "download", "size", "unpack", "confirm", "remove" }, rig.Log);
        Assert.Equal("Neuigkeiten", rig.TextOf("Changelog"));

        rig.RefusedStep = null;
        rig.Click("ApplyButton");
        await rig.UntilLogged("exit");
    }

    [Fact]
    public async Task SecondLinkClick_BringsTheWindowForward()
    {
        using var rig = new Rig();
        await rig.OpenAsync();
        await rig.OpenAsync();

        Assert.Equal(new[] { "changelog", "forward" }, rig.Log);
        Assert.Equal(1, rig.CreatedWindows);
    }

    [Fact]
    public async Task SecondUpdateClick_IsIgnoredWhileTheUpdateRuns()
    {
        using var rig = new Rig { BlockedStep = "download" };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilLogged("download");
        rig.Click("ApplyButton");
        rig.Release();
        await rig.UntilLogged("exit");

        Assert.Equal(AllSteps, rig.Log);
    }

    [Fact]
    public async Task NoStoredOffer_ChecksFirst()
    {
        using var rig = new Rig();
        await rig.OpenAsync(known: false);

        Assert.Equal(1, rig.Checks);
        Assert.True(rig.IsVisible("ApplyButton"));
    }

    [Fact]
    public async Task OtherCheckAlreadyRunning_WaitsForItsResult()
    {
        using var rig = new Rig();
        var answer = rig.BlockCheck();
        var other = rig.StartCheck();
        var opening = rig.StartOpen();
        Assert.True(rig.IsShown);
        Assert.False(opening.IsCompleted);
        answer.SetResult(rig.Offer);
        await Task.WhenAll(other, opening).WaitAsync(Limit);

        Assert.Equal(1, rig.Checks);
        Assert.True(rig.IsVisible("ApplyButton"));
    }

    [Fact]
    public async Task CheckThatDoesNotEnd_ClosesTheWindowAfterTheTimeLimit()
    {
        using var rig = new Rig(checkLimit: TimeSpan.FromMilliseconds(50));
        rig.BlockCheck();
        _ = rig.StartCheck();
        await rig.OpenAsync(known: false);

        Assert.Equal(1, rig.CreatedWindows);
        Assert.False(rig.IsShown);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public async Task CheckWithoutOffer_ClosesTheWindow()
    {
        using var rig = new Rig();
        rig.Offer = new UpdateResult(UpdateOutcome.NoOffer, null, null, null);
        await rig.OpenAsync(known: false);

        Assert.Equal(1, rig.CreatedWindows);
        Assert.False(rig.IsShown);
    }

    [Theory]
    [InlineData("changelog", "The update could not be prepared.")]
    [InlineData("editor", "The update could not be prepared.")]
    [InlineData("folder", "The update could not be prepared.")]
    [InlineData("space", "The update could not be prepared.")]
    [InlineData("download", "The download failed.")]
    [InlineData("size", "The update could not be prepared.")]
    [InlineData("unpack", "The update could not be prepared.")]
    [InlineData("confirm", "The update could not be prepared.")]
    [InlineData("event", "The update could not be started.")]
    [InlineData("start", "The update could not be started.")]
    [InlineData("wait", "The update could not be started.")]
    [InlineData("exit", "The update could not be started.")]
    public async Task ExceptionInAnyStep_CleansUpAndShowsASentence(string step, string sentence)
    {
        using var rig = new Rig { ThrowingStep = step };
        await rig.OpenAsync();
        if (step != "changelog") rig.Click("ApplyButton");
        await rig.UntilError(sentence);

        Assert.Equal(step is "changelog" or "editor" or "folder" ? 0 : 1, rig.Log.Count(s => s == "remove"));
        Assert.Equal(step is "wait" or "exit" ? 1 : 0, rig.Log.Count(s => s == "stop"));
        Assert.True(step == "exit" || !rig.Log.Contains("exit"));
    }

    [Theory]
    [InlineData("folder", "The update could not be prepared.", 0)]
    [InlineData("event", "The update could not be started.", 1)]
    [InlineData("start", "The update could not be started.", 1)]
    public async Task StepWithoutResult_CleansUpAndShowsASentence(string step, string sentence, int removed)
    {
        using var rig = new Rig { RefusedStep = step };
        await rig.OpenAsync();
        rig.Click("ApplyButton");
        await rig.UntilError(sentence);

        Assert.Equal(step, rig.Log.Last(s => s != "remove"));
        Assert.Equal(removed, rig.Log.Count(s => s == "remove"));
    }

    [Fact]
    public async Task FailedCleanup_StillRemovesTheFolderAndShowsTheError()
    {
        using var rig = new Rig(readyLimit: TimeSpan.Zero) { ThrowingStep = "stop" };
        await rig.OpenAsync();
        rig.Click("ApplyButton");
        await rig.UntilError("The update could not be started.");

        Assert.Equal(new[] { "stop", "remove" }, rig.Log.TakeLast(2));
    }

    [Fact]
    public async Task ReleaseWithoutPackage_ShowsAnErrorAndThePageCanBeOpened()
    {
        using var rig = new Rig();
        rig.Offer = rig.Offer with { Package = null };
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("ApplyButton");
        await rig.UntilError("The download failed.");
        rig.Click("OpenPageButton");

        Assert.Equal(new[] { "page https://example.invalid/release" }, rig.Log);
    }

    [Fact]
    public async Task Skip_StoresTheVersionAndCloses()
    {
        using var rig = new Rig();
        await rig.OpenAsync();
        rig.ClearLog();
        rig.Click("SkipButton");

        Assert.Equal(new[] { "skip 0.2.1" }, rig.Log);
        Assert.False(rig.IsShown);
    }

    [Theory]
    [InlineData("skip", "SkipButton")]
    [InlineData("page", "OpenPageButton")]
    public async Task ExceptionInAButtonStep_DoesNotReachTheApp(string step, string button)
    {
        using var rig = new Rig { ThrowingStep = step };
        await rig.OpenAsync();
        rig.Click(button);

        Assert.StartsWith(step, rig.Log.Last());
    }

    [Fact]
    public async Task Later_KeepsTheOfferAndTheWindowOpensAgain()
    {
        using var rig = new Rig();
        await rig.OpenAsync();
        rig.Click("LaterButton");

        Assert.False(rig.IsShown);
        Assert.Same(rig.Offer, rig.Seam.LastOffer);
        Assert.DoesNotContain(rig.Log, s => s.StartsWith("skip", StringComparison.Ordinal));
        await rig.OpenAsync();
        Assert.Equal(2, rig.CreatedWindows);
        Assert.True(rig.IsVisible("ApplyButton"));
    }

    [Fact]
    public async Task Progress_IsShownInTheWindow()
    {
        using var rig = new Rig { BlockedStep = "download" };
        await rig.OpenAsync();
        rig.Click("ApplyButton");
        await rig.Until(() => rig.TextOf("ProgressText") == "Downloading… 84 / 201 MiB");

        Assert.True(rig.IsVisible("CancelButton"));
    }

    private sealed class Rig : IDisposable
    {
        private readonly UiSession _ui = new();
        private readonly OpenTurzx.Core.Localization.LocalizationService? _previousTexts = OpenTurzx.App.Views.InfoLoc.Shared;
        private readonly List<string> _log = new();
        private readonly List<string> _onUiThread = new();
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly UpdateCoordinator _coordinator;
        private readonly int _uiThread;
        private TaskCompletionSource<UpdateResult>? _check;
        private UpdateWindow? _window;

        public Rig(TimeSpan? checkLimit = null, TimeSpan? readyLimit = null)
        {
            var texts = new OpenTurzx.Core.Localization.LocalizationService(
                new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
            OpenTurzx.App.Views.InfoLoc.Shared = texts;
            _uiThread = _ui.Invoke(() => Environment.CurrentManagedThreadId);
            Seam = new UpdateCheckSeam(new NoLauncher(), () =>
            {
                Checks++;
                return _check?.Task ?? Task.FromResult(Offer);
            }, new BannerViewModel(new NoBalloons(), () => DateTimeOffset.UnixEpoch));
            _coordinator = new UpdateCoordinator(new UpdateSteps
            {
                Check = () => Seam,
                CreateWindow = () =>
                {
                    CreatedWindows++;
                    _window = new UpdateWindow();
                    ThemeManager.Apply(ThemeMode.Dark, _window.Resources);
                    return _window;
                },
                Show = w => _ui.ShowOffscreen(() => w),
                BringForward = _ => Step("forward"),
                Text = key => texts.Get(key),
                Language = () => "de",
                InstalledVersion = () => "0.2.0",
                Skip = v => Step("skip", " " + v),
                OpenPage = u => Step("page", " " + u),
                IsEditorOpen = () =>
                {
                    Step("editor");
                    return EditorAnswers.Count > 0 && EditorAnswers.Dequeue();
                },
                CreateFolder = () => Background("folder") ? Folder : null,
                RemoveFolder = f =>
                {
                    Assert.Equal(Folder, f);
                    Background("remove");
                },
                HasStagingSpace = (f, bytes) =>
                {
                    Assert.Equal(Folder, f);
                    NeededBytes = bytes;
                    return Background("space");
                },
                HasUnpackedSpace = p => p == PackagePath && Background("size"),
                Download = DownloadAsync,
                Unpack = async (f, p, v, cancel) =>
                {
                    Assert.Equal((Folder, PackagePath), (f, p));
                    UnpackVersion = v;
                    Step("unpack");
                    await HoldAsync("unpack", cancel);
                    return UnpackResult;
                },
                ConfirmExit = async () =>
                {
                    Step("confirm");
                    await HoldAsync("confirm", CancellationToken.None);
                    return RefusedStep != "confirm";
                },
                CreateReadyEvent = () => Background("event") ? new FakeSignal(this) : null,
                StartApplier = f => f == Folder && Background("start") ? new FakeProcess(this) : null,
                Exit = async () =>
                {
                    NoteThread("exit");
                    Step("exit");
                    await HoldAsync("exit", CancellationToken.None);
                },
            }, checkLimit ?? HoldLimit, readyLimit ?? HoldLimit);
        }

        public UpdateResult Offer { get; set; } = new(UpdateOutcome.Offer, "v0.2.1", new Uri("https://example.invalid/release"), Notes,
            new UpdateAsset("OpenTURZX-0.2.1-win-x64.zip", new Uri("https://example.invalid/package"), 201 * MiB, new string('a', 64)),
            new UpdateAsset("CHANGELOG.md", new Uri("https://example.invalid/changelog"), 100, new string('b', 64)));

        public UpdateCheckSeam Seam { get; }
        public UpdateDownloadResult ChangelogResult { get; set; } = UpdateDownloadResult.Ok;
        public UpdateDownloadResult PackageResult { get; init; } = UpdateDownloadResult.Ok;
        public UpdateUnpackResult UnpackResult { get; init; } = UpdateUnpackResult.Ok;
        public Queue<bool> EditorAnswers { get; init; } = new();
        public bool Ready { get; init; } = true;
        public string? BlockedStep { get; init; }
        public string? ThrowingStep { get; init; }
        public string? RefusedStep { get; set; }

        public int Checks { get; private set; }
        public int CreatedWindows { get; private set; }
        public int DisposedSignals { get; private set; }
        public int DisposedProcesses { get; private set; }
        public long NeededBytes { get; private set; }
        public long PackageLimit { get; private set; }
        public long ChangelogLimit { get; private set; }
        public string? PackagePath { get; private set; }
        public string? ChangelogPath { get; private set; }
        public string? UnpackVersion { get; private set; }

        public string[] Log { get { lock (_log) return _log.ToArray(); } }
        public string[] OnUiThread { get { lock (_log) return _onUiThread.ToArray(); } }
        public bool IsShown => _ui.Invoke(() => _window is { IsVisible: true });

        public void ClearLog() { lock (_log) _log.Clear(); }
        public void Release() => _release.TrySetResult();
        public TaskCompletionSource<UpdateResult> BlockCheck() => _check = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task StartCheck() => _ui.Invoke(() => Seam.CheckNowAsync());
        public Task StartOpen() => _ui.Invoke(() => _coordinator.OpenAsync());

        public async Task OpenAsync(bool known = true)
        {
            if (known && Seam.LastOffer is null) await StartCheck().WaitAsync(Limit);
            await StartOpen().WaitAsync(Limit);
        }

        public void Click(string name) => _ui.Invoke(() =>
        {
            Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return 0;
        });

        public void Close() => _ui.Invoke(() => { Current.Close(); return 0; });
        public string TextOf(string name) => _ui.Invoke(() => Find<TextBlock>(name).Text);
        public bool IsVisible(string name) => _ui.Invoke(() => Find<FrameworkElement>(name).IsVisible);

        public Task UntilLogged(string step) => Until(() => Log.Contains(step));

        public async Task UntilError(string sentence)
        {
            await Until(() => IsVisible("ErrorText"));
            Assert.Equal(sentence, TextOf("ErrorText"));
        }

        public async Task Until(Func<bool> reached)
        {
            var watch = Stopwatch.StartNew();
            while (!reached())
            {
                Assert.True(watch.Elapsed < Limit, "Not reached in time. Steps: " + string.Join(", ", Log));
                await Task.Delay(10);
            }
        }

        public void Dispose()
        {
            Release();
            _ui.Dispose();
            OpenTurzx.App.Views.InfoLoc.Shared = _previousTexts;
        }

        private UpdateWindow Current => _window ?? throw new InvalidOperationException("No update window was created.");

        private T Find<T>(string name) where T : FrameworkElement => Assert.IsAssignableFrom<T>(Current.FindName(name));

        private void Step(string name, string detail = "")
        {
            lock (_log) _log.Add(name + detail);
            if (ThrowingStep == name) throw new InvalidOperationException("simulated failure");
        }

        private void NoteThread(string name)
        {
            if (Environment.CurrentManagedThreadId != _uiThread) return;
            lock (_log) _onUiThread.Add(name);
        }

        private bool Background(string name)
        {
            NoteThread(name);
            Step(name);
            if (BlockedStep == name) Assert.True(_release.Task.Wait(HoldLimit));
            return RefusedStep != name;
        }

        private Task HoldAsync(string name, CancellationToken cancel) =>
            BlockedStep == name ? _release.Task.WaitAsync(HoldLimit, cancel) : Task.CompletedTask;

        private async Task<UpdateDownloadResult> DownloadAsync(UpdateAsset asset, string path, long maxBytes,
            IProgress<UpdateDownloadProgress>? progress, CancellationToken cancel)
        {
            if (asset == Offer.Changelog)
            {
                (ChangelogPath, ChangelogLimit) = (path, maxBytes);
                Step("changelog");
                await HoldAsync("changelog", cancel);
                if (ChangelogResult == UpdateDownloadResult.Ok)
                    await File.WriteAllTextAsync(path, "<!-- lang:en -->\nNews\n<!-- lang:de -->\nNeuigkeiten\n", cancel);
                return ChangelogResult;
            }
            Assert.Equal(Offer.Package, asset);
            (PackagePath, PackageLimit) = (path, maxBytes);
            Step("download");
            progress?.Report(new UpdateDownloadProgress(84 * MiB, 201 * MiB));
            await HoldAsync("download", cancel);
            return PackageResult;
        }

        private static string LangDir()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "lang");
        }

        private sealed class FakeSignal(Rig rig) : IUpdateSignal
        {
            private bool _waited;

            // Waits in short turns are one step in the log.
            public bool Wait(TimeSpan time)
            {
                if (!_waited) rig.Background("wait");
                _waited = true;
                if (!rig.Ready) Thread.Sleep(time < TimeSpan.FromMilliseconds(10) ? time : TimeSpan.FromMilliseconds(10));
                return rig.Ready;
            }

            public void Dispose() => rig.DisposedSignals++;
        }

        private sealed class FakeProcess(Rig rig) : IUpdateProcess
        {
            public string? ProgramPath => null;
            public DateTime StartTime => DateTime.UnixEpoch;
            public bool WaitForExit(TimeSpan time) => false;
            public void Stop() => rig.Background("stop");
            public void Dispose() => rig.DisposedProcesses++;
        }

        private sealed class NoLauncher : IExternalLauncher
        {
            public void OpenFolder(string path) => throw new InvalidOperationException("No folder may be opened.");
            public void OpenUrl(string url) => throw new InvalidOperationException("No page may be opened.");
        }

        private sealed class NoBalloons : IBalloonSink
        {
            public void Show(string kind, string text) { }
        }
    }
}
