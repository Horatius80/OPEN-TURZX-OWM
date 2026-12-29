// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 3.1-3.2 + ruling AS1. Headless: recording fake scheduler only; never creates real tasks.
public sealed class AutostartTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private const string Exe = @"C:\Apps\OpenTURZX\OpenTurzx.App.exe";
    private const string OtherExe = @"D:\Old\OpenTurzx.App.exe";
    private const string SpacedExe = @"C:\Program Files\Open TURZX\OpenTurzx.App.exe";
    private const string User = @"DESKTOP-TEST\tester";

    private static AutostartOptions Opts(int delay = 20, string? port = null, string exe = Exe) =>
        new(exe, delay, port, User);

    private static XElement Child(XElement parent, string name) =>
        parent.Element(Ns + name) ?? throw new InvalidOperationException($"missing <{name}> under <{parent.Name.LocalName}>");

    private static XElement Trigger(XDocument doc) =>
        Child(Child(doc.Root!, "Triggers"), "LogonTrigger");

    private static XElement Exec(XDocument doc) =>
        Child(Child(doc.Root!, "Actions"), "Exec");

    private static XElement Principal(XDocument doc) =>
        Child(Child(doc.Root!, "Principals"), "Principal");

    private static XElement Settings(XDocument doc) =>
        Child(doc.Root!, "Settings");

    private static string CommandOf(string xml) => Exec(XDocument.Parse(xml)).Element(Ns + "Command")?.Value
        ?? throw new InvalidOperationException("missing <Command>");

    // Recording fake: stores the last XML written, counts calls, can be told to throw (policy simulation).
    private sealed class RecordingScheduler : ITaskSchedulerService
    {
        public string? Stored;
        public List<string> Created { get; } = new();
        public int DeleteCalls;
        public Exception? CreateError;
        public Exception? DeleteError;

        public void Create(string xml)
        {
            if (CreateError is not null) throw CreateError;
            Created.Add(xml);
            Stored = xml;
        }

        public void Delete()
        {
            if (DeleteError is not null) throw DeleteError;
            DeleteCalls++;
            Stored = null;
        }

        public string? QueryXml() => Stored;
    }

    // ---- BuildXml: document shape (AS1: schema 1.2, UTF-16) ----

    [Fact]
    public void BuildXml_IsTaskSchema12WithUtf16Declaration()
    {
        var xml = AutostartTask.BuildXml(Opts());
        var doc = XDocument.Parse(xml);

        Assert.Equal(Ns + "Task", doc.Root!.Name);
        Assert.Equal("1.2", doc.Root.Attribute("version")?.Value);
        Assert.Equal("UTF-16", doc.Declaration?.Encoding);
    }

    [Fact]
    public void BuildXml_IsDeterministic()
    {
        Assert.Equal(AutostartTask.BuildXml(Opts(20, "COM5")), AutostartTask.BuildXml(Opts(20, "COM5")));
    }

    // ---- Trigger: logon of the current user with delay ----

    [Theory]
    [InlineData(20, "PT20S")]
    [InlineData(0, "PT0S")]
    [InlineData(300, "PT5M")]
    public void Trigger_IsLogonOfUserWithDelay(int delay, string expectedDuration)
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts(delay)));
        var trigger = Trigger(doc);

        Assert.Equal(User, Child(trigger, "UserId").Value);
        Assert.Equal(expectedDuration, Child(trigger, "Delay").Value);
    }

    [Theory]
    [InlineData(-5, "PT0S")]
    [InlineData(999, "PT16M39S")]
    public void Trigger_DelayNegativeIsClampedOnlyAtLowerBound(int delay, string expectedDuration)
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts(delay)));

        Assert.Equal(expectedDuration, Child(Trigger(doc), "Delay").Value);
    }

    // ---- Action: exe path as Command, arguments separate ----

    [Fact]
    public void Exec_NoPort_CommandIsExePathAndArgumentsAutostartOnly()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts(port: null)));
        var exec = Exec(doc);

        Assert.Equal(Exe, Child(exec, "Command").Value);
        Assert.Equal("--autostart", Child(exec, "Arguments").Value);
    }

    [Fact]
    public void Exec_WithPort_ArgumentsIncludePort()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts(port: "COM5")));
        var exec = Exec(doc);

        Assert.Equal(Exe, Child(exec, "Command").Value);
        Assert.Equal("--autostart --port COM5", Child(exec, "Arguments").Value);
    }

    [Fact]
    public void Exec_EmptyPort_TreatedAsNotSet()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts(port: "")));

        Assert.Equal("--autostart", Child(Exec(doc), "Arguments").Value);
    }

    [Fact]
    public void Exec_PathWithSpaces_CommandIsExactPathWithoutQuotes()
    {
        var command = CommandOf(AutostartTask.BuildXml(Opts(exe: SpacedExe)));

        Assert.Equal(SpacedExe, command);
        Assert.DoesNotContain('"', command);
    }

    // ---- Principal and settings ----

    [Fact]
    public void Principal_IsCurrentUserInteractiveHighest()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts()));
        var principal = Principal(doc);

        Assert.Equal(User, Child(principal, "UserId").Value);
        Assert.Equal("InteractiveToken", Child(principal, "LogonType").Value);
        Assert.Equal("HighestAvailable", Child(principal, "RunLevel").Value);
    }

    [Fact]
    public void BuildXml_HasNoPriorityElement()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts()));
        var priorityElements = doc.Descendants().Where(e => e.Name.LocalName == "Priority").ToList();
        Assert.True(priorityElements.Count == 0, "Expected no Priority element in BuildXml output.");
    }

    [Fact]
    public void Settings_MatchSection31()
    {
        var doc = XDocument.Parse(AutostartTask.BuildXml(Opts()));
        var settings = Settings(doc);

        Assert.Equal("IgnoreNew", Child(settings, "MultipleInstancesPolicy").Value);
        Assert.Equal("false", Child(settings, "DisallowStartIfOnBatteries").Value);
        Assert.Equal("false", Child(settings, "StopIfGoingOnBatteries").Value);
        Assert.Equal("PT0S", Child(settings, "ExecutionTimeLimit").Value);
        Assert.Equal("true", Child(settings, "StartWhenAvailable").Value);

        var restart = Child(settings, "RestartOnFailure");
        Assert.Equal("3", Child(restart, "Count").Value);
        Assert.Equal("PT1M", Child(restart, "Interval").Value);
    }

    // ---- Reconcile (sec 3.2) ----

    // Same task semantics as BuildXml, but as schtasks would re-export it: single-quoted attributes,
    // no XML declaration, extra RegistrationInfo/Date, different whitespace and element layout.
    private static string ReformattedTaskXml(string exe, string args) => $"""
<Task version='1.2' xmlns='http://schemas.microsoft.com/windows/2004/02/mit/task'>
    <RegistrationInfo>
        <Date>2026-11-14T09:00:00</Date>
        <Author>{User}</Author>
    </RegistrationInfo>
    <Triggers>
        <LogonTrigger>
            <Delay>PT20S</Delay>
            <UserId>{User}</UserId>
            <Enabled>true</Enabled>
        </LogonTrigger>
    </Triggers>
    <Actions Context='Author'>
        <Exec>
            <Command>{exe}</Command>
            <Arguments>{args}</Arguments>
        </Exec>
    </Actions>
</Task>
""";

    [Fact]
    public void Reconcile_Enabled_TaskSemanticallyEqualButReformatted_DoesNothing()
    {
        // Same Exec Command, Arguments and LogonTrigger Delay as Opts() (no port) -> must not recreate.
        var fake = new RecordingScheduler { Stored = ReformattedTaskXml(Exe, "--autostart") };

        var result = AutostartReconciler.Reconcile(true, Opts(delay: 20, port: null), fake);

        Assert.Equal(AutostartReconcileResult.NoChange, result);
        Assert.Empty(fake.Created);
        Assert.Equal(0, fake.DeleteCalls);
    }

    [Fact]
    public void Reconcile_Enabled_SameExeDifferentPortArguments_Recreates()
    {
        // Same exe, but stored task was registered with --port COM4; wanted is --port COM5 -> recreate.
        var fake = new RecordingScheduler { Stored = ReformattedTaskXml(Exe, "--autostart --port COM4") };
        var opts = Opts(delay: 20, port: "COM5");

        var result = AutostartReconciler.Reconcile(true, opts, fake);

        Assert.Equal(AutostartReconcileResult.Recreated, result);
        Assert.Single(fake.Created);
        Assert.Equal(AutostartTask.BuildXml(opts), fake.Created[0]);
        Assert.Equal("--autostart --port COM5", Child(Exec(XDocument.Parse(fake.Stored!)), "Arguments").Value);
    }

    [Fact]
    public void Reconcile_Enabled_StoredLeastPrivilegeTask_IsSemanticallyEqual()
    {
        // Existing LeastPrivilege task: SemanticallyEqual does not compare RunLevel -> today's NoChange.
        var xml = ReformattedTaskXml(Exe, "--autostart");
        var storedWithLeastPrivilege = xml.Replace(
            "</LogonTrigger>",
            "</LogonTrigger>\n    <Principals>\n        <Principal>\n            <UserId>" + User + "</UserId>\n            <LogonType>InteractiveToken</LogonType>\n            <RunLevel>LeastPrivilege</RunLevel>\n        </Principal>\n    </Principals>");
        var fake = new RecordingScheduler { Stored = storedWithLeastPrivilege };

        var result = AutostartReconciler.Reconcile(true, Opts(delay: 20, port: null), fake);

        Assert.Equal(AutostartReconcileResult.NoChange, result);
        Assert.Empty(fake.Created);
        Assert.Equal(0, fake.DeleteCalls);
    }

    [Fact]
    public void Reconcile_Enabled_TaskMissing_Creates()
    {
        var fake = new RecordingScheduler();
        var opts = Opts();

        var result = AutostartReconciler.Reconcile(true, opts, fake);

        Assert.Equal(AutostartReconcileResult.Created, result);
        Assert.Single(fake.Created);
        Assert.Equal(AutostartTask.BuildXml(opts), fake.Created[0]);
        Assert.Equal(Exe, CommandOf(fake.Stored!));
    }

    [Fact]
    public void Reconcile_Enabled_TaskPointsToOtherExe_Recreates()
    {
        var fake = new RecordingScheduler { Stored = AutostartTask.BuildXml(Opts(exe: OtherExe)) };

        var result = AutostartReconciler.Reconcile(true, Opts(), fake);

        Assert.Equal(AutostartReconcileResult.Recreated, result);
        Assert.Equal(Exe, CommandOf(fake.Stored!));
        Assert.Contains(AutostartTask.BuildXml(Opts()), fake.Created);
    }

    [Fact]
    public void Reconcile_Enabled_TaskSame_DoesNothing()
    {
        var fake = new RecordingScheduler { Stored = AutostartTask.BuildXml(Opts()) };

        var result = AutostartReconciler.Reconcile(true, Opts(), fake);

        Assert.Equal(AutostartReconcileResult.NoChange, result);
        Assert.Empty(fake.Created);
        Assert.Equal(0, fake.DeleteCalls);
    }

    [Fact]
    public void Reconcile_Disabled_TaskExists_Deletes()
    {
        var fake = new RecordingScheduler { Stored = AutostartTask.BuildXml(Opts()) };

        var result = AutostartReconciler.Reconcile(false, Opts(), fake);

        Assert.Equal(AutostartReconcileResult.Deleted, result);
        Assert.Equal(1, fake.DeleteCalls);
        Assert.Null(fake.Stored);
        Assert.Empty(fake.Created);
    }

    [Fact]
    public void Reconcile_Disabled_TaskMissing_DoesNothing()
    {
        var fake = new RecordingScheduler();

        var result = AutostartReconciler.Reconcile(false, Opts(), fake);

        Assert.Equal(AutostartReconcileResult.NoChange, result);
        Assert.Equal(0, fake.DeleteCalls);
        Assert.Empty(fake.Created);
    }

    // ---- Apply (sec 3.2 toggle; failure -> result, caller reverts setting) ----

    [Fact]
    public void Apply_Enabled_Success_ReportsSucceeded()
    {
        var fake = new RecordingScheduler();

        var result = AutostartReconciler.Apply(true, Opts(), fake);

        Assert.True(result.Succeeded);
        Assert.Null(result.Reason);
        Assert.Equal(Exe, CommandOf(fake.Stored!));
    }

    [Fact]
    public void Apply_Enabled_CreateBlockedByPolicy_ReportsFailureWithReason()
    {
        var fake = new RecordingScheduler { CreateError = new UnauthorizedAccessException("blocked by group policy") };

        var result = AutostartReconciler.Apply(true, Opts(), fake);

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Contains("policy", result.Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_Disabled_DeleteFails_ReportsFailureWithReason()
    {
        var fake = new RecordingScheduler
        {
            Stored = AutostartTask.BuildXml(Opts()),
            DeleteError = new UnauthorizedAccessException("blocked by group policy"),
        };

        var result = AutostartReconciler.Apply(false, Opts(), fake);

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }
}
