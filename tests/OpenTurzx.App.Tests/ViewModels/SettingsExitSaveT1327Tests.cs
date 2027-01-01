// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

public sealed class SettingsExitSaveT1327Tests
{
    private sealed class Lines : TraceListener
    {
        private readonly StringBuilder _text = new();

        public string Text
        {
            get { lock (_text) return _text.ToString(); }
        }

        public override void Write(string? message)
        {
            lock (_text) _text.Append(message);
        }

        public override void WriteLine(string? message)
        {
            lock (_text) _text.AppendLine(message);
        }
    }

    private sealed class FailingStore : IAppSettingsStore
    {
        public int WriteCount => 0;

        public string? Read(string key) => null;

        public void Write(string key, string value) => throw new IOException("secret-detail");
    }

    [Fact]
    public async Task ExitWithSave_Failing_IsTracedByTypeOnly_AndExitProceeds()
    {
        var vm = new SettingsViewModel(new FailingStore(), new FakeFpsStatusSource(FpsState.Off),
            new FakeDialogService { Answer = true });
        Assert.True(vm.SetPending("Set.General.AutostartDelay", "7").Accepted);
        var lines = new Lines();
        Trace.Listeners.Add(lines);
        try
        {
            Assert.True(await vm.ConfirmExitAsync());
        }
        finally { Trace.Listeners.Remove(lines); }

        Assert.Equal("set.error.save", vm.SaveMessage);
        Assert.Contains("exit save failed: IOException", lines.Text);
        Assert.DoesNotContain("secret-detail", lines.Text);
    }

    [Theory]
    [InlineData("Set.Model.Cpu")]
    [InlineData("Set.Model.Gpu")]
    [InlineData("Set.Model.Ram")]
    public async Task ModelBox_UncheckThenRecheckAuto_IsNotAnUnsavedChange(string id)
    {
        var dialogs = new FakeDialogService();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off),
            dialogs, null, null, null, null, _ => "Detected name");

        vm.SetModelAuto(id, false);
        Assert.True(vm.HasUnsaved);
        vm.SetModelAuto(id, true);

        Assert.False(vm.HasUnsaved);
        Assert.True(await vm.ConfirmExitAsync());
        Assert.Empty(dialogs.Requests);
    }

    [Fact]
    public void ModelBox_RecheckAuto_OverAStoredName_IsAnUnsavedChange()
    {
        var store = new FakeAppSettingsStore();
        store.Write("telemetry.modelOverride.cpu", "My CPU");
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(),
            null, null, null, null, _ => "Detected name");

        vm.SetModelAuto("Set.Model.Cpu", true);

        Assert.True(vm.HasUnsaved);
    }
}
