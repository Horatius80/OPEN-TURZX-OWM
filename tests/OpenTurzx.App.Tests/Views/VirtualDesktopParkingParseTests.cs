// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// Windowless: pure byte/GUID logic only.
public class VirtualDesktopParkingParseTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();
    private static byte[] Pack(params Guid[] g) => g.SelectMany(x => x.ToByteArray()).ToArray();

    [Fact] public void ParseIds_ReadsAllGuids() => Assert.Equal(new[] { A, B, C }, VirtualDesktopParking.ParseIds(Pack(A, B, C)));
    [Fact] public void ParseIds_NullOrEmpty_IsEmpty()
    {
        Assert.Empty(VirtualDesktopParking.ParseIds(null));
        Assert.Empty(VirtualDesktopParking.ParseIds(Array.Empty<byte>()));
    }
    [Fact] public void ParseIds_IgnoresTrailingPartialChunk()
        => Assert.Equal(new[] { A }, VirtualDesktopParking.ParseIds(Pack(A).Concat(new byte[7]).ToArray()));
    [Fact] public void ParseCurrent_ShortOrNull_IsNull()
    {
        Assert.Null(VirtualDesktopParking.ParseCurrent(null));
        Assert.Null(VirtualDesktopParking.ParseCurrent(new byte[15]));
        Assert.Equal(A, VirtualDesktopParking.ParseCurrent(Pack(A)));
    }
    [Fact] public void PickTarget_SingleDesktop_IsNull() => Assert.Null(VirtualDesktopParking.PickTarget(new[] { A }, A));
    [Fact] public void PickTarget_SkipsCurrent()
    {
        Assert.Equal(B, VirtualDesktopParking.PickTarget(new[] { A, B, C }, A));
        Assert.Equal(A, VirtualDesktopParking.PickTarget(new[] { A, B, C }, B));
    }
    [Fact] public void PickTarget_UnknownCurrent_TakesSecond() => Assert.Equal(B, VirtualDesktopParking.PickTarget(new[] { A, B }, null));
    [Fact] public void PickTarget_AllEqualCurrent_IsNull() => Assert.Null(VirtualDesktopParking.PickTarget(new[] { A, A }, A));
}
