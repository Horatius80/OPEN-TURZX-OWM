// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T321 / UD:7: UsbDeviceRestarter drives a fake ISetupDiDeviceControl only. Never touches real SetupApi or a real device.
public sealed class UsbRestartTests
{
    private const string PanelId = @"USB\VID_1D6B&PID_0106\SN0001";
    private const string PanelId2 = @"USB\VID_1A86&PID_5722\SN0002";
    private const string NonPanel = @"USB\VID_046D&PID_C52B\SN9";
    private const string ChildId = @"USB\VID_1D6B&PID_0106&MI_00\6&ABC&0&0000";

    private sealed class FakeControl : ISetupDiDeviceControl
    {
        private readonly IReadOnlyList<string> _ids;
        public bool DisableResult = true;
        public bool EnableResult = true;
        public int EnableCallCount = 0;
        public int EnableFailuresLeft = 0;
        public string? FailDisableId;
        public string? FailEnableId;
        public List<string> Calls { get; } = new();
        public FakeControl(params string[] ids) { _ids = ids; }
        public IReadOnlyList<string> PresentUsbInstanceIds() => _ids;
        public bool Disable(string instanceId) { Calls.Add("D:" + instanceId); return DisableResult && instanceId != FailDisableId; }
        public bool Enable(string instanceId)
        {
            Calls.Add("E:" + instanceId); EnableCallCount++;
            if (EnableFailuresLeft > 0) { EnableFailuresLeft--; return false; }
            return EnableResult && instanceId != FailEnableId;
        }
    }

    private static UsbDeviceRestarter Restarter(FakeControl f, List<int>? sleeps = null, List<string>? log = null) =>
        new(f, ms => sleeps?.Add(ms), line => log?.Add(line));

    // Every Disable must be followed by at least one Enable of the same id.
    private static void AssertEveryDisableReEnabled(FakeControl f)
    {
        for (int i = 0; i < f.Calls.Count; i++)
            if (f.Calls[i].StartsWith("D:", System.StringComparison.Ordinal))
                Assert.Contains("E:" + f.Calls[i].Substring(2), f.Calls.Skip(i + 1));
    }

    private static string[] DisableThenEnables(string id, int enables) =>
        new[] { "D:" + id }.Concat(Enumerable.Repeat("E:" + id, enables)).ToArray();

    [Fact]
    public void OnePanel_DisablesThenEnables()
    {
        var f = new FakeControl(PanelId);
        Assert.True(Restarter(f).Restart());
        Assert.Equal(new[] { "D:" + PanelId, "E:" + PanelId }, f.Calls);
    }

    [Fact]
    public void NoInstances_ReturnsFalseNoCalls()
    {
        var f = new FakeControl();
        Assert.False(Restarter(f).Restart());
        Assert.Empty(f.Calls);
    }

    [Fact]
    public void OnlyNonPanelOrNonUsb_ReturnsFalseNoCalls()
    {
        var f = new FakeControl(NonPanel, @"ACPI\PNP0A08\0");
        Assert.False(Restarter(f).Restart());
        Assert.Empty(f.Calls);
    }

    [Fact]
    public void ChildInterface_IgnoredParentMatched()
    {
        var f = new FakeControl(ChildId, PanelId);
        Assert.True(Restarter(f).Restart());
        Assert.Equal(new[] { "D:" + PanelId, "E:" + PanelId }, f.Calls);
    }

    [Fact]
    public void DisableFails_EnablesOnce_ReturnsFalse()
    {
        var f = new FakeControl(PanelId) { DisableResult = false };
        Assert.False(Restarter(f).Restart());
        Assert.Equal(DisableThenEnables(PanelId, 1), f.Calls);
        AssertEveryDisableReEnabled(f);
    }

    [Fact]
    public void DisableFails_EnableAlsoFails_SingleEnableNoSleep()
    {
        var sleeps = new List<int>();
        var f = new FakeControl(PanelId) { DisableResult = false, EnableResult = false };
        Assert.False(Restarter(f, sleeps).Restart());
        Assert.Equal(DisableThenEnables(PanelId, 1), f.Calls);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void EnableAlwaysFails_TenTriesWith500MsBetween_ReturnsFalse()
    {
        var sleeps = new List<int>();
        var f = new FakeControl(PanelId) { EnableResult = false };
        Assert.False(Restarter(f, sleeps).Restart());
        Assert.Equal(DisableThenEnables(PanelId, 10), f.Calls);
        Assert.Equal(Enumerable.Repeat(500, 9), sleeps);
        AssertEveryDisableReEnabled(f);
    }

    [Fact]
    public void EnableFailsNineTimes_ThenSucceeds_ReturnsTrue()
    {
        var sleeps = new List<int>();
        var f = new FakeControl(PanelId) { EnableFailuresLeft = 9 };
        Assert.True(Restarter(f, sleeps).Restart());
        Assert.Equal(10, f.EnableCallCount);
        Assert.Equal(Enumerable.Repeat(500, 9), sleeps);
        AssertEveryDisableReEnabled(f);
    }

    [Fact]
    public void LowerCaseId_StillMatches()
    {
        const string lower = @"usb\vid_1d6b&pid_0106\sn0001";
        var f = new FakeControl(lower);
        Assert.True(Restarter(f).Restart());
        Assert.Equal(new[] { "D:" + lower, "E:" + lower }, f.Calls);
    }

    [Fact]
    public void TwoPanels_SequentialOrder()
    {
        var f = new FakeControl(PanelId, PanelId2);
        Assert.True(Restarter(f).Restart());
        Assert.Equal(new[] { "D:" + PanelId, "E:" + PanelId, "D:" + PanelId2, "E:" + PanelId2 }, f.Calls);
    }

    [Fact]
    public void TwoPanels_FirstDisableFails_SecondStillRestarted()
    {
        var f = new FakeControl(PanelId, PanelId2) { FailDisableId = PanelId };
        Assert.False(Restarter(f).Restart());
        Assert.Equal(new[] { "D:" + PanelId, "E:" + PanelId, "D:" + PanelId2, "E:" + PanelId2 }, f.Calls);
        AssertEveryDisableReEnabled(f);
    }

    [Fact]
    public void TwoPanels_FirstEnableFails_SecondStillRestarted()
    {
        var f = new FakeControl(PanelId, PanelId2) { FailEnableId = PanelId };
        Assert.False(Restarter(f).Restart());
        Assert.Equal(DisableThenEnables(PanelId, 10).Concat(DisableThenEnables(PanelId2, 1)), f.Calls);
        AssertEveryDisableReEnabled(f);
    }

    [Fact]
    public void Failures_LogOneLineEach_VidPidOnly()
    {
        var log = new List<string>();
        var f = new FakeControl(PanelId) { DisableResult = false, EnableResult = false };
        Assert.False(Restarter(f, log: log).Restart());
        Assert.Equal(2, log.Count);
        Assert.Contains("Disable", log[0]);
        Assert.Contains("Enable", log[1]);
        Assert.All(log, line =>
        {
            Assert.Contains("VID_1D6B&PID_0106", line);
            Assert.DoesNotContain("SN0001", line);
            Assert.DoesNotContain(@"USB\", line);
        });
    }

    [Fact]
    public void Success_LogsNothing()
    {
        var log = new List<string>();
        Assert.True(Restarter(new FakeControl(PanelId), log: log).Restart());
        Assert.Empty(log);
    }

    // T911: read-only real SetupAPI checks only. Never call Disable/Enable/Restart on SetupApiDeviceControl here.
    // A USB root hub is present on the machine but exposes no USB_DEVICE interface (same as a disabled panel).
    [Fact]
    public void RealControl_ListsPresentDeviceWithoutUsbDeviceInterface()
    {
        Assert.Contains(new SetupApiDeviceControl().PresentUsbInstanceIds(), IsRootHub);
    }

    [Fact]
    public void RealControl_CanLocate_OnlyExistingDevices()
    {
        var rootHub = new SetupApiDeviceControl().PresentUsbInstanceIds().First(IsRootHub);
        Assert.True(SetupApiDeviceControl.CanLocate(rootHub));
        Assert.False(SetupApiDeviceControl.CanLocate(@"USB\VID_0000&PID_0000\NOPE"));
        Assert.False(SetupApiDeviceControl.CanLocate(string.Empty));
    }

    private static bool IsRootHub(string id) => id.StartsWith(@"USB\ROOT_HUB", System.StringComparison.OrdinalIgnoreCase);

    // T1224: scoped restart touches only the named panel.
    [Fact]
    public void TwoPanels_ScopedRestart_TouchesOnlyTarget()
    {
        var f = new FakeControl(PanelId, PanelId2);
        var restarter = Restarter(f);
        Assert.True(restarter.Restart(PanelId));
        Assert.Equal(new[] { "D:" + PanelId, "E:" + PanelId }, f.Calls);
    }

    // T1224: instance not found -> no calls, no exception, one log line with no serial and no USB\ prefix.
    [Fact]
    public void ScopedRestart_NotFound_NoCalls_OneLogLine()
    {
        var log = new List<string>();
        var f = new FakeControl(PanelId);
        var restarter = Restarter(f, log: log);
        Assert.False(restarter.Restart(@"USB\VID_0000&PID_0000\NOPE"));
        Assert.Empty(f.Calls);
        Assert.Single(log);
        Assert.DoesNotContain("SN0001", log[0]);
        Assert.DoesNotContain(@"USB\", log[0]);
    }

    // T1224: case-insensitive match for scoped restart.
    [Fact]
    public void ScopedRestart_CaseInsensitive_Matches()
    {
        const string lower = @"usb\vid_1d6b&pid_0106\sn0001";
        var f = new FakeControl(lower);
        var restarter = Restarter(f);
        Assert.True(restarter.Restart(PanelId));
        Assert.Equal(new[] { "D:" + lower, "E:" + lower }, f.Calls);
    }
}
