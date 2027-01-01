// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// The steps of the update as used by the real app. No network, no started process, no window.
[Collection("Views")]
public sealed class UpdateStepsFactoryTests : IDisposable
{
    private const string Releases = "https://github.com/Horatius80/Open-TURZX-OWM/releases";
    private const string LatestRelease = Releases + "/latest";
    private const int UnpackedBytes = 3000;

    private readonly string _dir = Directory.CreateTempSubdirectory("otx-steps-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData(Releases, Releases)]
    [InlineData(Releases + "/tag/v9.9.9", Releases + "/tag/v9.9.9")]
    [InlineData(null, LatestRelease)]
    [InlineData("http://github.com/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9", LatestRelease)]
    [InlineData("https://github.com.example.org/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9", LatestRelease)]
    [InlineData("https://github.com:8443/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9", LatestRelease)]
    [InlineData("https://user@github.com/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9", LatestRelease)]
    [InlineData("https://github.com/other/project/releases/tag/v9.9.9", LatestRelease)]
    [InlineData("https://github.com/Horatius80/Open-TURZX-OWM/releases-other", LatestRelease)]
    [InlineData("https://github.com/Horatius80/Open-TURZX-OWM/releases/../../../other/project", LatestRelease)]
    [InlineData("file:///C:/Windows/notepad.exe", LatestRelease)]
    public void OpenPage_OpensOnlyReleasePagesOfTheProject(string? page, string opened)
    {
        var launcher = new FakeLauncher();

        UpdateStepsFactory.OpenPage(launcher, page is null ? null : new Uri(page));

        Assert.Equal(opened, Assert.Single(launcher.Urls));
    }

    [Theory]
    [InlineData(2 * UnpackedBytes, true)]
    [InlineData(2 * UnpackedBytes - 1, false)]
    public void UnpackedSpace_OnOneDrive_IsNeededTwice(long free, bool expected)
    {
        string package = WritePackage();
        var asked = new List<string>();

        bool fits = UpdateStepsFactory.HasUnpackedSpace(package, Path.Combine(_dir, "app"), root =>
        {
            asked.Add(root);
            return free;
        });

        Assert.Equal(expected, fits);
        Assert.All(asked, root => Assert.Equal(Path.GetPathRoot(_dir), root));
        Assert.NotEmpty(asked);
    }

    [Theory]
    [InlineData(UnpackedBytes, UnpackedBytes, true)]
    [InlineData(UnpackedBytes - 1, UnpackedBytes, false)]
    [InlineData(UnpackedBytes, UnpackedBytes - 1, false)]
    public void UnpackedSpace_OnTwoDrives_IsNeededOnEach(long stagingFree, long appFree, bool expected)
    {
        string package = WritePackage();
        string staging = Path.GetPathRoot(_dir)!;
        string app = staging.StartsWith("Q", StringComparison.OrdinalIgnoreCase) ? @"R:\" : @"Q:\";

        bool fits = UpdateStepsFactory.HasUnpackedSpace(package, app + "OpenTURZX",
            root => root == app ? appFree : root == staging ? stagingFree : throw new ArgumentException(root));

        Assert.Equal(expected, fits);
    }

    // The unpack step reports the damaged file; a missing space message would be wrong.
    [Fact]
    public void UnpackedSpace_OfABrokenPackage_IsLeftToTheUnpackStep()
    {
        string package = Path.Combine(_dir, "broken.zip");
        File.WriteAllText(package, "this is not a zip file");

        Assert.True(UpdateStepsFactory.HasUnpackedSpace(package, _dir, _ => 0));
    }

    [Theory]
    [InlineData(@"C:\Users\Test\AppData\Roaming\OpenTURZX")]
    [InlineData(@"c:\users\test\appdata\roaming\openturzx\")]
    public void Applier_WithDefaultSettings_GetsNoSettingsFolder(string settings)
    {
        var start = UpdateStepsFactory.ApplierStart(_dir, 4321, settings, @"C:\Users\Test\AppData\Roaming\OpenTURZX");

        Assert.Equal(new[] { "--apply-update", "--parent", "4321" }, start.ArgumentList);
        Assert.Equal(Path.Combine(_dir, "files", "OpenTURZX.exe"), start.FileName);
        Assert.Equal(Path.Combine(_dir, "files"), start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Empty(start.Arguments);
    }

    [Fact]
    public void Applier_WithOtherSettings_GetsTheFolderAsOneArgument_ThatTheAppUnderstands()
    {
        const string settings = @"D:\My settings\turzx";

        var start = UpdateStepsFactory.ApplierStart(_dir, 4321, settings, @"C:\Users\Test\AppData\Roaming\OpenTURZX");

        Assert.Equal(new[] { "--apply-update", "--parent", "4321", "--settings-dir", settings }, start.ArgumentList);
        Assert.Equal(settings, LaunchArgs.Parse(start.ArgumentList.ToArray()).SettingsDir);
    }

    [Fact]
    public void ReadyEvent_IsSetByTheNewVersion_AndIsNotSharedWithAnotherUpdate()
    {
        int pid = Random.Shared.Next(int.MaxValue / 2, int.MaxValue);
        using IUpdateSignal? ready = UpdateStepsFactory.CreateReadyEvent(pid);
        Assert.NotNull(ready);

        Assert.Null(UpdateStepsFactory.CreateReadyEvent(pid));
        Assert.False(ready.Wait(TimeSpan.Zero));
        Assert.True(new WindowsUpdateSystem("").SignalReady(pid));
        Assert.True(ready.Wait(TimeSpan.Zero));
    }

    [Fact]
    public async Task Exit_DoesNotAskAgain()
    {
        int asked = 0, exits = 0;
        UpdateSteps steps = Create(() => NewSeam(),
            confirmExit: () => { asked++; return Task.FromResult(true); },
            exit: () => { exits++; return Task.CompletedTask; });

        Assert.True(await steps.ConfirmExit());
        Assert.Equal((1, 0), (asked, exits));
        await steps.Exit();
        Assert.Equal((1, 1), (asked, exits));
    }

    [Fact]
    public void Check_IsReadAgainForEveryClick()
    {
        UpdateCheckSeam current = NewSeam();
        UpdateSteps steps = Create(() => current);
        Assert.Same(current, steps.Check());

        current = NewSeam();
        int finished = 0;
        current.Checked += () => finished++;

        Assert.Same(current, steps.Check());
        steps.Skip("9.9.9");
        Assert.Equal(1, finished);
    }

    private UpdateSteps Create(Func<UpdateCheckSeam> check, Func<Task<bool>>? confirmExit = null, Func<Task>? exit = null) =>
        UpdateStepsFactory.Create(check, new FakeLauncher(), _dir,
            createWindow: () => throw new NotSupportedException(),
            show: _ => throw new NotSupportedException(),
            bringForward: _ => throw new NotSupportedException(),
            hasOpenEditors: () => false,
            confirmExit: confirmExit ?? (() => throw new NotSupportedException()),
            exit: exit ?? (() => throw new NotSupportedException()));

    private UpdateCheckSeam NewSeam() => new(new FakeLauncher(), _dir);

    private string WritePackage()
    {
        string path = Path.Combine(_dir, "package.zip");
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (int size in new[] { UnpackedBytes - 1000, 1000 })
        {
            using Stream entry = zip.CreateEntry("file" + size).Open();
            entry.Write(new byte[size]);
        }
        return path;
    }

    private sealed class FakeLauncher : IExternalLauncher
    {
        public List<string> Urls { get; } = new();

        public void OpenFolder(string path) => throw new NotSupportedException();
        public void OpenUrl(string url) => Urls.Add(url);
    }
}
