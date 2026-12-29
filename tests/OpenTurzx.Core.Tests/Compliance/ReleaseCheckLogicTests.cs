// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Release.Tests;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// Planted-fault tests for the release check logic (linked from OpenTurzx.Release.Tests\ReleaseCheckLogic.cs).
public sealed class ReleaseCheckLogicTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "otx-rel-" + Guid.NewGuid().ToString("N"));

    public ReleaseCheckLogicTests()
    {
        Directory.CreateDirectory(_root);
        Plant("OpenTURZX.dll");
        Plant("lang/en.json");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private void Plant(string rel)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "x");
    }

    [Fact]
    public void CleanFolder_HasNoViolations()
    {
        Assert.Empty(ReleaseCheckLogic.BannedDllViolations(_root));
        Assert.Empty(ReleaseCheckLogic.DriverFiles(_root));
        Assert.Empty(ReleaseCheckLogic.ManufacturerNames(_root));
        Assert.Empty(ReleaseCheckLogic.KernelTraceOrDiaDlls(_root));
        Assert.Empty(ReleaseCheckLogic.GpuVendorDlls(_root));
        Assert.Empty(ReleaseCheckLogic.PdbFiles(_root));
    }

    [Theory]
    [InlineData("Newtonsoft.Json.dll")]
    [InlineData("sub/DotNetZip.dll")]
    [InlineData("SixLabors.ImageSharp.dll")]
    [InlineData("hidlibrary.DLL")]
    [InlineData("HWiNFO64.dll")]
    [InlineData("sub/HWiNFO32.dll")]
    public void A6_DetectsPlantedBannedDll(string rel)
    {
        Plant(rel);
        Assert.Single(ReleaseCheckLogic.BannedDllViolations(_root));
    }

    [Theory]
    [InlineData("x.sys")]
    [InlineData("drv/x.inf")]
    [InlineData("x.cat")]
    [InlineData("WinRing0x64.dll")]
    [InlineData("PawnIO.bin")]
    public void A7_DetectsPlantedDriverFile(string rel)
    {
        Plant(rel);
        Assert.Single(ReleaseCheckLogic.DriverFiles(_root));
    }

    [Theory]
    [InlineData("TURZX.exe")]
    [InlineData("themes/a.turtheme")]
    [InlineData("UsbMonitor.dll")]
    [InlineData("Unispace-Bold.ttf")]
    public void A8_DetectsPlantedManufacturerName(string rel)
    {
        Plant(rel);
        Assert.Single(ReleaseCheckLogic.ManufacturerNames(_root));
    }

    [Theory]
    [InlineData("KernelTraceControl.dll")]
    [InlineData("x64/msdia140.dll")]
    public void A15_DetectsPlantedKernelTraceDll(string rel)
    {
        Plant(rel);
        Assert.Single(ReleaseCheckLogic.KernelTraceOrDiaDlls(_root));
    }

    [Theory]
    [InlineData("nvml.dll")]
    [InlineData("amdadlx64.dll")]
    [InlineData("atiadlxx.dll")]
    public void A15_DetectsPlantedGpuVendorDll(string rel)
    {
        Plant(rel);
        Assert.Single(ReleaseCheckLogic.GpuVendorDlls(_root));
    }

    [Fact]
    public void A15_DetectsPlantedPdb()
    {
        Plant("OpenTURZX.pdb");
        Assert.Single(ReleaseCheckLogic.PdbFiles(_root));
    }

    [Fact]
    public void A4_MatchingNames_NoMismatch()
    {
        Plant("Foo.Bar.dll");
        var (missing, extra) = ReleaseCheckLogic.NoticesMismatch(_root, "| Foo.Bar | 1.0 | foo.bar.dll |");
        Assert.Empty(missing);
        Assert.Empty(extra);
    }

    [Fact]
    public void A4_DetectsMissingName()
    {
        Plant("Foo.Bar.dll");
        Plant("Baz.dll");
        var (missing, extra) = ReleaseCheckLogic.NoticesMismatch(_root, "Foo.Bar.dll");
        Assert.Equal(new[] { "Baz.dll" }, missing);
        Assert.Empty(extra);
    }

    [Fact]
    public void A4_DetectsExtraName()
    {
        Plant("Foo.Bar.dll");
        var (missing, extra) = ReleaseCheckLogic.NoticesMismatch(_root, "Foo.Bar.dll and Ghost.dll");
        Assert.Empty(missing);
        Assert.Equal(new[] { "Ghost.dll" }, extra);
    }

    private void PlantFfmpegPayload(string? skip)
    {
        foreach (var rel in new[] { "ffmpeg.exe", "ffprobe.exe", "licenses/COPYING.GPLv3" })
            if (rel != skip)
                Plant(rel);
        File.WriteAllText(Path.Combine(_root, "THIRD-PARTY-NOTICES.md"), "| ffmpeg.exe, ffprobe.exe | FFmpeg |");
    }

    [Fact]
    public void T322_CompleteFfmpegPayload_NoProblems()
    {
        PlantFfmpegPayload(null);
        Assert.Empty(ReleaseCheckLogic.FfmpegPayloadProblems(_root));
    }

    [Theory]
    [InlineData("ffmpeg.exe")]
    [InlineData("ffprobe.exe")]
    [InlineData("licenses/COPYING.GPLv3")]
    public void T322_DetectsMissingFfmpegPayloadFile(string rel)
    {
        PlantFfmpegPayload(rel);
        Assert.Equal(new[] { rel }, ReleaseCheckLogic.FfmpegPayloadProblems(_root));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no third-party video tools")]
    public void T322_DetectsNoticeWithoutFfmpeg(string? notices)
    {
        PlantFfmpegPayload(null);
        var path = Path.Combine(_root, "THIRD-PARTY-NOTICES.md");
        if (notices is null)
            File.Delete(path);
        else
            File.WriteAllText(path, notices);
        Assert.Equal(new[] { "THIRD-PARTY-NOTICES.md: FFmpeg" }, ReleaseCheckLogic.FfmpegPayloadProblems(_root));
    }
}
