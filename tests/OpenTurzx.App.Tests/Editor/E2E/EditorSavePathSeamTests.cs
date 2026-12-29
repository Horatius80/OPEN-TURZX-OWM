// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T551: E2E SaveTo must reach the real File.SaveAs command path through the SavePathOverride seam.
public class EditorSavePathSeamTests
{
    [Fact]
    public void EditorWindow_HasSavePathOverrideSeam()
    {
        var p = typeof(EditorWindow).GetProperty("SavePathOverride", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(p);
        Assert.Equal(typeof(Func<string?>), p!.PropertyType);
    }
}
