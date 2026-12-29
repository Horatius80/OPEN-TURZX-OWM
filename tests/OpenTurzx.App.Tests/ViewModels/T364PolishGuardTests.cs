// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Reflection;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T364 (X-023/X-024): the orphan Dlg.SelfCheck id and the stale stub wording are removed; default stubs keep throwing.
public sealed class T364ContractsPolishGuardTests
{
    private const string OrphanId = "Dlg.SelfCheck";
    private const string StaleText = "RED stub";

    [Fact]
    public void Registry_HasNo_DlgSelfCheck_OrphanId()
    {
        Assert.DoesNotContain(OrphanId, UiIdRegistry.LoadAll());
    }

    [Fact]
    public void Source_HasNo_DlgSelfCheck_Literal()
    {
        Assert.DoesNotContain(OrphanId, ReadSource("src", "OpenTurzx.App.ViewModels", "ui-ids.json"));
    }

    [Fact]
    public void UiIdRegistryTests_RequiredIds_HasNo_DlgSelfCheck()
    {
        Assert.DoesNotContain(OrphanId, ReadSource("tests", "OpenTurzx.App.Tests", "ViewModels", "UiIdRegistryTests.cs"));
    }

    [Theory]
    [InlineData("Duplicate", new object[] { "t" })]
    [InlineData("ExportOpenFormat", new object[] { "t", "d" })]
    [InlineData("ExportTurtheme", new object[] { "t", "d", "1.0" })]
    [InlineData("ImportFile", new object[] { "t", DuplicatePolicy.Skip })]
    public void ThemeLibraryDefault_StillThrows_WithoutStaleText(string name, object[] args)
    {
        MethodInfo method = typeof(IThemeLibrary).GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!;
        Assert.NotNull(method);
        IThemeLibrary library = new FakeThemeLibrary(); // overrides none of the four default bodies

        var thrown = Assert.Throws<TargetInvocationException>(() => method.Invoke(library, args));
        var inner = Assert.IsType<NotImplementedException>(thrown.InnerException);

        Assert.DoesNotContain("RED", inner.Message);
    }

    [Fact]
    public void ThemeDeviceApplier_Source_HasNo_RED_stub_Comment()
    {
        string source = ReadSource("src", "OpenTurzx.App", "Shell", "ThemeDeviceApplier.cs");

        Assert.DoesNotContain(StaleText, source);
        Assert.Contains("ApplyManual", source);
    }

    [Fact]
    public void Contracts_ItThemeLibrary_Source_HasNo_RED_stub_Comment()
    {
        Assert.DoesNotContain(StaleText, ReadSource("src", "OpenTurzx.App.ViewModels", "Contracts.cs"));
    }

    private static string ReadSource(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null &&
               !(File.Exists(Path.Combine(dir.FullName, "lang", "en.json")) &&
                 Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App"))))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, Path.Combine(parts)));
    }
}
