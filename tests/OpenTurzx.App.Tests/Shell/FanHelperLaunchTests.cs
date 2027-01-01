// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Reflection;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S26 B4 RED (CEO decision, S32 feature inventory D; overrides S26-provider Nemesis answer 4): NO consent setting.
// Helper is launched for fans iff fan demand AND PawnIO installed. PawnIO probe = app-side read-only registry probe
// (HKLM Uninstall\PawnIO DisplayVersion, 64-bit view), injected via seam ComposeOptions.PawnIoProbe (fake in tests).
// PawnIO missing -> no UAC, IFanSensors.Current.Status = Missing. UAC declined (1223) -> Declined, no re-prompt this session.
// Compose WITHOUT an FPS source (fps==null path, Adapters.cs ~548-558). Fakes only: WireLauncher / WirePipe.
// Seams not yet present are asserted by reflection ("seam missing") so the RED failure names the missing contract.
public sealed class FanHelperLaunchTests : IDisposable
{
    private const int HelperPid = 7777;
    private const int ErrorCancelled = 1223;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-fanwire-" + Guid.NewGuid().ToString("N"));

    public FanHelperLaunchTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // (a) PawnIO missing + fan demand -> launcher never called (no UAC); IFanSensors.Current.Status == Missing.
    [Fact]
    public void PawnIoMissing_FanDemand_NeverLaunchesHelper_AndStatusIsMissing()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: false);
        IFanSensors sensors = FanSeam(devices);
        SetFanDemand(devices, true);
        Assert.Empty(launcher.Requests);
        Assert.Equal(FanStatus.Missing, sensors.Current.Status);
    }

    // (b) PawnIO installed -> the helper is launched once at startup, before any fan demand.
    [Fact]
    public void PawnIoInstalled_LaunchesHelperOnce_AtStartup()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: true);
        IFanSensors sensors = FanSeam(devices);
        Assert.IsType<HelperFpsClient>(sensors);
        Assert.Single(launcher.Requests); // warm-up during the splash, so the values are there when the window opens
    }

    // (c) PawnIO installed + fan demand + UAC declined (1223) -> Status Declined; no re-prompt in the same session.
    [Fact]
    public void PawnIoInstalled_FanDemand_UacDeclined_StatusDeclined_NoRePromptSameSession()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(null, ErrorCancelled));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: true);
        IFanSensors sensors = FanSeam(devices);
        SetFanDemand(devices, true);
        SetFanDemand(devices, true);
        Assert.Single(launcher.Requests);
        Assert.Equal(FanStatus.Declined, sensors.Current.Status);
    }

    // (f) PawnIO installed + fan demand only -> launched once; client FanDemand=true, FpsDemand=false; Current comes from the client.
    [Fact]
    public void PawnIoInstalled_FanDemandOnly_LaunchesOnce_ClientFanDemandTrue_FpsDemandFalse_CurrentFromClient()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: true);
        IFanSensors sensors = FanSeam(devices);
        SetFanDemand(devices, true);
        Assert.Single(launcher.Requests);
        HelperFpsClient client = Assert.IsType<HelperFpsClient>(sensors);
        Assert.True(client.FanDemand);
        Assert.False(client.FpsDemand);
        Assert.Same(((IFanSensors)client).Current, sensors.Current);
    }

    // (d) PawnIO installed + FPS demand + fan demand -> one helper; FpsDemand=true and FanDemand=true.
    [Fact]
    public void PawnIoInstalled_FpsAndFanDemand_OneHelper_BothDemandFlagsTrue()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: true);
        IFanSensors sensors = FanSeam(devices);
        SetFpsDemand(devices, true);
        SetFanDemand(devices, true);
        Assert.Single(launcher.Requests);
        HelperFpsClient client = Assert.IsType<HelperFpsClient>(sensors);
        Assert.True(client.FpsDemand);
        Assert.True(client.FanDemand);
    }

    // Review (1): fan demand turns off -> client FanDemand=false; helper stays alive, no new launch (no UAC later).
    [Fact]
    public void FanDemandOff_AfterLaunch_ClearsClientFanDemand_AndNeverRelaunches()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: true);
        IFanSensors sensors = FanSeam(devices);
        SetFanDemand(devices, true);
        SetFanDemand(devices, false);
        HelperFpsClient client = Assert.IsType<HelperFpsClient>(sensors);
        Assert.False(client.FanDemand);
        Assert.Single(launcher.Requests);
    }

    // Review (2): a demand change on the UI thread while the UAC launch is pending must return within 200 ms.
    [Fact]
    public void DemandChange_WhileUacLaunchPending_ReturnsWithin200Ms()
    {
        var launcher = new BlockingLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = ComposeWithDefaultRunner(launcher, new WirePipe(HelperPid), pawnIoInstalled: true);
        try
        {
            SetFanDemand(devices, true);
            Assert.True(launcher.Entered.Wait(TimeSpan.FromSeconds(5)), "UAC launch never started");
            AssertReturnsWithin200Ms(() => SetFanDemand(devices, false), "DemandFanKeys(false)");
            AssertReturnsWithin200Ms(() => SetFpsDemand(devices, true), "DemandFpsKeys(true)");
        }
        finally
        {
            launcher.ReleaseLaunch();
        }
    }

    // Review (3): launch failed (file missing, not declined) -> latched for the session; later demand changes never relaunch.
    [Fact]
    public void LaunchFailed_FileMissing_LatchesSession_NoRelaunchOnLaterDemandChanges()
    {
        const int ErrorFileNotFound = 2;
        var launcher = new WireLauncher(new ElevatedLaunchResult(null, ErrorFileNotFound));
        using ComposedDevices devices = Compose(launcher, pawnIoInstalled: true);
        SetFanDemand(devices, true);
        SetFanDemand(devices, false);
        SetFanDemand(devices, true);
        SetFpsDemand(devices, true);
        Assert.Single(launcher.Requests);
    }

    private static void AssertReturnsWithin200Ms(Action call, string what)
    {
        System.Threading.Tasks.Task task = System.Threading.Tasks.Task.Run(call);
        Assert.True(task.Wait(TimeSpan.FromMilliseconds(200)),
            $"{what} blocked the caller for more than 200 ms while the UAC launch was pending");
    }

    private ComposedDevices ComposeWithDefaultRunner(IElevatedLauncher launcher, IHelperPipeConnector pipe, bool pawnIoInstalled) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(WithSeam(o, "PawnIoProbe", (Func<bool>)(() => pawnIoInstalled)) with
        {
            ElevatedLauncher = launcher,
            HelperPipeConnector = pipe,
            HelperAppDirectory = _dir,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        }));

    // Fake UAC launch: Entered is set when Launch starts; Launch blocks until ReleaseLaunch (bounded at 10 s).
    private sealed class BlockingLauncher : IElevatedLauncher
    {
        private readonly ElevatedLaunchResult _result;
        private readonly System.Threading.ManualResetEventSlim _release = new(false);

        public BlockingLauncher(ElevatedLaunchResult result) => _result = result;

        public System.Threading.ManualResetEventSlim Entered { get; } = new(false);

        public void ReleaseLaunch() => _release.Set();

        public ElevatedLaunchResult Launch(ElevatedLaunchRequest request)
        {
            Entered.Set();
            _release.Wait(TimeSpan.FromSeconds(10));
            return _result;
        }
    }

    private ComposedDevices Compose(WireLauncher launcher, bool pawnIoInstalled) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(WithSeam(o, "PawnIoProbe", (Func<bool>)(() => pawnIoInstalled)) with
        {
            ElevatedLauncher = launcher,
            HelperPipeConnector = new WirePipe(HelperPid),
            HelperAppDirectory = _dir,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
        }));

    // Seam: ComposeOptions.PawnIoProbe (Func<bool>), read-only HKLM Uninstall\PawnIO DisplayVersion probe (64-bit view). Missing today.
    private static T WithSeam<T>(T options, string name, object value) where T : notnull
    {
        PropertyInfo? pi = typeof(T).GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.True(pi is not null, $"seam missing: ComposeOptions.{name} (Func<bool> PawnIO installed probe; HKLM Uninstall\\PawnIO DisplayVersion, 64-bit view)");
        pi!.SetValue(options, value);
        return options;
    }

    // Seam: ComposedDevices exposes the fan sensor source (IFanSensors over the helper client). Missing today.
    private static IFanSensors FanSeam(ComposedDevices devices)
    {
        PropertyInfo? pi = typeof(ComposedDevices).GetProperty("FanSensors", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(pi is not null, "seam missing: ComposedDevices.FanSensors (IFanSensors; helper client when PawnIO installed and fan demand)");
        var sensors = pi!.GetValue(devices) as IFanSensors;
        Assert.NotNull(sensors);
        return sensors!;
    }

    // Seam: demand-sink entry for fan keys (cpu.fan / fan.*), the production path of Adapters.cs demandSink (~597).
    private static void SetFanDemand(ComposedDevices devices, bool on) => InvokeDemandSeam(devices, "DemandFanKeys", on);

    // Seam: demand-sink entry for FPS keys (fps.*), the production path that sets FpsDemand (FpsDemandKeys ~432).
    private static void SetFpsDemand(ComposedDevices devices, bool on) => InvokeDemandSeam(devices, "DemandFpsKeys", on);

    private static void InvokeDemandSeam(ComposedDevices devices, string name, bool on)
    {
        MethodInfo? mi = typeof(ComposedDevices).GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.True(mi is not null, $"seam missing: ComposedDevices.{name}(bool) (demand-sink entry, Adapters.cs ~597)");
        mi!.Invoke(devices, new object[] { on });
    }
}
