// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 Step 1 RAM reader (docs/specs/S24-model-name-source.md "Step 1 RAM reader").
// Under test: OpenTurzx.Core.Telemetry.SmbiosMemory.Parse(byte[] rsmb) -> IReadOnlyList<RamModule>
// Rules: skip 8-byte RawSMBIOSData header; walk structures (type, length, handle, formatted area,
// string set ending 00 00); Type 17 only; Size 0 = empty slot; Size 0x7FFF -> Extended Size (MB);
// Size bit15 = KB unit; GB = MB / 1024; type = MemoryType (0x12); speed = Configured Speed (0x20)
// if > 0 else Speed (0x15); maker = Manufacturer string (0x17), trimmed, blank/"Unknown" -> null;
// truncated or garbage input -> no throw, parsed-so-far; null/empty -> empty list.
public sealed class SmbiosMemoryTests
{
    private const string GSkill = "G Skill Intl";

    [Fact]
    public void Parse_TwoIdenticalSticksAndEmptySlot_ReturnsTwoModulesWithFields()
    {
        var rsmb = Rsmb(
            Structure(new byte[] { 1, 0x08, 0x00, 0x00, 1, 0, 0, 0 }, "Vendor"), // Type 1, not RAM
            Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 6000, maker: GSkill),
            Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 6000, maker: GSkill),
            Type17(sizeWord: 0, memoryType: 0x22, speed: 4800, configuredSpeed: 6000, maker: null),
            Structure(new byte[] { 127, 0x04, 0x7F, 0x7F }));

        var modules = SmbiosMemory.Parse(rsmb);

        Assert.Equal(2, modules.Count);
        foreach (var m in modules)
        {
            Assert.Equal(GSkill, m.Maker);
            Assert.Equal(16.0, m.CapacityGb);
            Assert.Equal(0x22, m.SmbiosType);
            Assert.Equal(6000, m.SpeedMts);
        }
    }

    [Fact]
    public void Parse_ExtendedSizeSentinel_UsesExtendedSizeMb()
    {
        // Size 0x7FFF -> Extended Size dword at 0x1C = 49152 MB = 48 GB.
        var rsmb = Rsmb(Type17(sizeWord: 0x7FFF, memoryType: 0x22, speed: 4800, configuredSpeed: 6000,
            maker: GSkill, extendedSizeMb: 49152));

        var modules = SmbiosMemory.Parse(rsmb);

        var m = Assert.Single(modules);
        Assert.Equal(48.0, m.CapacityGb);
    }

    [Fact]
    public void Parse_PartNumber_IsExposedTrimmed()
    {
        // Part Number string (index at 0x1A) with surrounding spaces -> trimmed value on RamModule.PartNumber.
        var rsmb = Rsmb(Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 3600,
            maker: GSkill, partNumber: "  F5-6000J3038F16G  "));

        var m = Assert.Single(SmbiosMemory.Parse(rsmb));

        Assert.Equal("F5-6000J3038F16G", m.PartNumber);
    }

    [Fact]
    public void Parse_BlankPartNumber_IsNull()
    {
        // Blank (whitespace-only) Part Number string -> PartNumber null, module still parsed.
        var rsmb = Rsmb(Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 3600,
            maker: GSkill, partNumber: "   "));

        var m = Assert.Single(SmbiosMemory.Parse(rsmb));

        Assert.Equal(16.0, m.CapacityGb);
        Assert.Null(m.PartNumber);
    }

    [Fact]
    public void Parse_NoPartNumberIndex_IsNull()
    {
        // Part Number index 0 (absent) -> PartNumber null.
        var rsmb = Rsmb(Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 3600,
            maker: GSkill));

        var m = Assert.Single(SmbiosMemory.Parse(rsmb));

        Assert.Null(m.PartNumber);
    }

    [Fact]
    public void Parse_SizeBit15Set_IsKilobyteUnit()
    {
        // 0x8000 | 0x0400 = 1024 KB = 1 MB -> 1 / 1024 GB.
        var rsmb = Rsmb(Type17(sizeWord: 0x8000 | 0x0400, memoryType: 0x22, speed: 4800,
            configuredSpeed: 6000, maker: GSkill));

        var modules = SmbiosMemory.Parse(rsmb);

        var m = Assert.Single(modules);
        Assert.Equal(1.0 / 1024.0, m.CapacityGb, 9);
    }

    [Fact]
    public void Parse_ConfiguredSpeedZero_FallsBackToSpeed()
    {
        var rsmb = Rsmb(Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 0,
            maker: GSkill));

        var modules = SmbiosMemory.Parse(rsmb);

        var m = Assert.Single(modules);
        Assert.Equal(4800, m.SpeedMts);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("Unknown")]
    [InlineData("")]
    public void Parse_BlankOrUnknownManufacturer_MakerIsNull(string manufacturer)
    {
        var rsmb = Rsmb(Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 6000,
            maker: manufacturer));

        var modules = SmbiosMemory.Parse(rsmb);

        var m = Assert.Single(modules);
        Assert.Null(m.Maker);
        Assert.Equal(16.0, m.CapacityGb);
    }

    [Fact]
    public void Parse_TruncatedBuffer_NoThrow_ReturnsModulesParsedSoFar()
    {
        // Full buffer: Type 17 (complete), Type 17 (complete), Type 127. Cut 30 bytes off the end,
        // which removes Type 127 and leaves the second Type 17 cut short inside its formatted area.
        var full = Rsmb(
            Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 6000, maker: GSkill),
            Type17(sizeWord: 0x4000, memoryType: 0x22, speed: 4800, configuredSpeed: 6000, maker: GSkill),
            Structure(new byte[] { 127, 0x04, 0x7F, 0x7F }));
        var truncated = full[..^30];

        var modules = SmbiosMemory.Parse(truncated);

        var m = Assert.Single(modules);
        Assert.Equal(GSkill, m.Maker);
        Assert.Equal(16.0, m.CapacityGb);
    }

    [Fact]
    public void Parse_NullOrEmptyInput_ReturnsEmptyList()
    {
        var fromNull = SmbiosMemory.Parse(null!);
        var fromEmpty = SmbiosMemory.Parse(Array.Empty<byte>());

        Assert.NotNull(fromNull);
        Assert.Empty(fromNull);
        Assert.NotNull(fromEmpty);
        Assert.Empty(fromEmpty);
    }

    // ---- SMBIOS byte fixture helpers ----

    // RawSMBIOSData: Used20CallingMethod, MajorVersion(3), MinorVersion(0), DmiRevision, Length dword, then structures.
    private static byte[] Rsmb(params byte[][] structures)
    {
        var body = structures.SelectMany(s => s).ToArray();
        var rsmb = new byte[8 + body.Length];
        rsmb[1] = 3;
        rsmb[2] = 0;
        BitConverter.GetBytes((uint)body.Length).CopyTo(rsmb, 4);
        body.CopyTo(rsmb, 8);
        return rsmb;
    }

    // Formatted area (type, length, handle, fields) followed by strings and the 00 00 string-set terminator.
    private static byte[] Structure(byte[] formatted, params string[] strings)
    {
        var bytes = new List<byte>(formatted);
        foreach (var s in strings)
        {
            bytes.AddRange(Encoding.ASCII.GetBytes(s));
            bytes.Add(0);
        }
        bytes.Add(0);
        return bytes.ToArray();
    }

    // Type 17 (Memory Device), formatted length 0x28 per SMBIOS 3.x offsets.
    private static byte[] Type17(ushort sizeWord, byte memoryType, ushort speed, ushort configuredSpeed,
        string? maker, uint extendedSizeMb = 0, string? partNumber = null)
    {
        var f = new byte[0x28];
        f[0] = 17;
        f[1] = 0x28;
        BitConverter.GetBytes((ushort)0x0011).CopyTo(f, 2);
        BitConverter.GetBytes(sizeWord).CopyTo(f, 0x0C);
        f[0x12] = memoryType;
        BitConverter.GetBytes(speed).CopyTo(f, 0x15);
        // String indices (1-based, 0 = none): Manufacturer 0x17, Part Number 0x1A.
        var strings = new List<string>();
        if (maker is not null) { strings.Add(maker); f[0x17] = (byte)strings.Count; }
        if (partNumber is not null) { strings.Add(partNumber); f[0x1A] = (byte)strings.Count; }
        BitConverter.GetBytes(extendedSizeMb).CopyTo(f, 0x1C);
        BitConverter.GetBytes(configuredSpeed).CopyTo(f, 0x20);
        return Structure(f, strings.ToArray());
    }
}
