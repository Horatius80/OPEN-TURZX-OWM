// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// AdlxGpuDevices acquires a process-wide AdlxRuntime.Shared (refcounted). Classes touching it must not run in parallel:
// otherwise one test's live refcount makes another test's non-loadable instance report IsLoaded = true.
[CollectionDefinition("Adlx", DisableParallelization = true)]
public sealed class AdlxCollection { }

// Test-only read of the private refcount on the shared holder. No product change.
internal static class AdlxRefCount
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    internal static int Current()
    {
        var runtimeType = typeof(AdlxGpuDevices).GetNestedType("AdlxRuntime", BindingFlags.NonPublic);
        Assert.NotNull(runtimeType);
        var shared = runtimeType!.GetField("Shared", Any);
        Assert.NotNull(shared);
        var refs = runtimeType.GetField("_refs", Any);
        Assert.NotNull(refs);
        var instance = shared!.GetValue(null);
        Assert.NotNull(instance);
        return Assert.IsType<int>(refs!.GetValue(instance));
    }

    internal static void AssertReleased() => Assert.Equal(0, Current());
}
