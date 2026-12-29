// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

public class StartupProgressTests
{
    private static StartupProgress Create() => new(key => key);

    [Fact]
    public void Complete_InOrder_FractionIsExact()
    {
        var progress = Create();
        var fractions = new List<double> { progress.Fraction };

        foreach (var step in Enum.GetValues<StartupStep>())
        {
            Assert.False(progress.IsComplete);
            progress.Complete(step);
            fractions.Add(progress.Fraction);
        }

        Assert.Equal(new[] { 0.0, 0.2, 0.4, 0.6, 0.8, 1.0 }, fractions);
        Assert.True(progress.IsComplete);
    }

    [Fact]
    public void Complete_InOrder_ShowsStepTableAndEachCategoryOnce()
    {
        var progress = Create();
        var shown = new List<(string, string)> { (progress.Category, progress.Step) };
        progress.Changed += () => shown.Add((progress.Category, progress.Step));

        foreach (var step in Enum.GetValues<StartupStep>())
            progress.Complete(step);

        Assert.Equal(
            new[]
            {
                ("splash.cat.loading", "splash.step.settings"),
                ("splash.cat.loading", "splash.step.devices"),
                ("splash.cat.searching", "splash.step.displays"),
                ("splash.cat.checking", "splash.step.autostart"),
                ("splash.cat.checking", "splash.step.sensors"),
                // All done: the last step stays on screen.
                ("splash.cat.checking", "splash.step.sensors"),
            },
            shown);
        Assert.Equal(
            new[] { "splash.cat.loading", "splash.cat.searching", "splash.cat.checking" },
            shown.Select(s => s.Item1).Distinct());
    }

    [Fact]
    public void Complete_OutOfOrder_ShowsFirstUnfinishedStep()
    {
        var progress = Create();

        progress.Complete(StartupStep.Sensors);
        progress.Complete(StartupStep.Displays);

        Assert.Equal(0.4, progress.Fraction);
        Assert.Equal("splash.step.settings", progress.Step);

        progress.Complete(StartupStep.Settings);
        progress.Complete(StartupStep.Devices);

        Assert.Equal(0.8, progress.Fraction);
        Assert.Equal("splash.cat.checking", progress.Category);
        Assert.Equal("splash.step.autostart", progress.Step);
    }

    [Fact]
    public void Complete_Duplicate_CountsOnceAndDoesNotRaiseChanged()
    {
        var progress = Create();
        var changes = 0;
        progress.Changed += () => changes++;

        progress.Complete(StartupStep.Settings);
        progress.Complete(StartupStep.Settings);

        Assert.Equal(0.2, progress.Fraction);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Complete_Concurrent_CountsEveryStepExactlyOnce()
    {
        for (var run = 0; run < 200; run++)
        {
            var progress = Create();
            var changes = 0;
            progress.Changed += () => Interlocked.Increment(ref changes);

            Parallel.For(0, 40, i => progress.Complete((StartupStep)(i % 5)));

            Assert.Equal(1.0, progress.Fraction);
            Assert.True(progress.IsComplete);
            Assert.Equal(5, changes);
        }
    }

    [Fact]
    public void MissingKey_ShowsMarkerFromLoc()
    {
        var progress = new StartupProgress(key => "[!" + key + "]");

        Assert.Equal("[!splash.cat.loading]", progress.Category);
        Assert.Equal("[!splash.step.settings]", progress.Step);
    }
}
