// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 CEO ruling DT1: disk.temp via IOCTL_STORAGE_QUERY_PROPERTY (StorageDeviceTemperatureProperty).
public class DiskTemperatureTests
{
    [Theory]
    [InlineData("0 C:", 0)]
    [InlineData("1", 1)]
    [InlineData("12 D: E:", 12)]
    public void InstanceName_MapsToDiskNumber(string name, int expected)
        => Assert.Equal(expected, StorageTemperature.DiskNumberFromInstance(name));

    [Theory]
    [InlineData("_Total")]
    [InlineData("garbage")]
    [InlineData("")]
    [InlineData("-1 C:")]
    [InlineData("99999999999 C:")]
    public void InstanceName_NonDisk_IsNull(string name)
        => Assert.Null(StorageTemperature.DiskNumberFromInstance(name));

    private static byte[] Buffer(uint version = 40, uint size = 40, ushort infoCount = 1, short temp = 37, int total = 40)
    {
        var b = new byte[total];
        if (total >= 8) { BinaryPrimitives.WriteUInt32LittleEndian(b, version); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), size); }
        if (total >= 14) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), infoCount);
        if (total >= 28) BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(26), temp);
        return b;
    }

    [Fact]
    public void Parse_ValidBuffer_ReturnsDegC()
        => Assert.Equal(37.0, StorageTemperature.ParseDescriptor(Buffer(temp: 37)));

    [Fact]
    public void Parse_UsesFirstInfoEntry()
    {
        var b = Buffer(version: 56, size: 56, infoCount: 2, temp: 41, total: 56);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(42), 60);
        Assert.Equal(41.0, StorageTemperature.ParseDescriptor(b));
    }

    [Fact] public void Parse_VersionTooSmall_Null() => Assert.Null(StorageTemperature.ParseDescriptor(Buffer(version: 8)));
    [Fact] public void Parse_SizeTooSmall_Null() => Assert.Null(StorageTemperature.ParseDescriptor(Buffer(size: 8)));
    [Fact] public void Parse_InfoCountZero_Null() => Assert.Null(StorageTemperature.ParseDescriptor(Buffer(infoCount: 0)));
    [Fact] public void Parse_BufferTruncated_Null() => Assert.Null(StorageTemperature.ParseDescriptor(Buffer(total: 20)));
    [Fact] public void Parse_Empty_Null() => Assert.Null(StorageTemperature.ParseDescriptor(ReadOnlySpan<byte>.Empty));
    [Theory]
    [InlineData(short.MinValue)]
    [InlineData(short.MaxValue)]
    [InlineData(-100)]
    [InlineData(200)]
    public void Parse_SentinelOrOutOfRange_Null(short t) => Assert.Null(StorageTemperature.ParseDescriptor(Buffer(temp: t)));

    [Fact]
    public void Cache_ServesWithin5s_RequeriesAfter()
    {
        long now = 1000; int calls = 0; double v = 30;
        var c = new StorageTemperatureCache(n => { calls++; return v; }, () => now);
        Assert.Equal(30.0, c.Get(0));
        v = 35; now += 4999;
        Assert.Equal(30.0, c.Get(0));
        Assert.Equal(1, calls);
        now += 1;
        Assert.Equal(35.0, c.Get(0));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Cache_IsPerDisk()
    {
        int calls = 0;
        var c = new StorageTemperatureCache(n => { calls++; return 20 + n; }, () => 0);
        Assert.Equal(20.0, c.Get(0));
        Assert.Equal(21.0, c.Get(1));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Cache_QueryThrows_Null()
    {
        var c = new StorageTemperatureCache(n => throw new InvalidOperationException("boom"), () => 0);
        Assert.Null(c.Get(0));
    }

    [Fact]
    public void Cache_NullResult_IsAlsoCached()
    {
        long now = 0; int calls = 0;
        var c = new StorageTemperatureCache(n => { calls++; return null; }, () => now);
        Assert.Null(c.Get(3)); Assert.Null(c.Get(3));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void RealQuery_BadDisk_NullAndNeverThrows() => Assert.Null(StorageTemperature.Query(987654));
}
