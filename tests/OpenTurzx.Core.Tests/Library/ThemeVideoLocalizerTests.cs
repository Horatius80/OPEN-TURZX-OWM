// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Library;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

public class ThemeVideoLocalizerTests
{
    private static string Theme(string dir, string ext) =>
        "{ \"name\": \"t\", \"canvas\": { \"width\": 1920, \"height\": 480 }, \"elements\": [ { \"kind\": \"video\", \"id\": \"e001\", \"externalPath\": " + JsonValue.Create(ext)!.ToJsonString() + " } ] }";

    [Fact]
    public void Localize_CopiesVendorClipToStore_AndRewritesPath()
    {
        string root = Path.Combine(Path.GetTempPath(), "ot-loc-" + Guid.NewGuid().ToString("N"));
        try
        {
            string vendor = Path.Combine(root, "TURZX-OW");
            Directory.CreateDirectory(Path.Combine(vendor, "theme", "4801920"));
            Directory.CreateDirectory(Path.Combine(vendor, "video", "4801920"));
            string turtheme = Path.Combine(vendor, "theme", "4801920", "2.turtheme");
            File.WriteAllBytes(turtheme, new byte[] { 1 });
            byte[] clip = { 1, 2, 3, 4, 5 };
            File.WriteAllBytes(Path.Combine(vendor, "video", "4801920", "2.mp4"), clip);
            string themeDir = Path.Combine(root, "lib", "abc");
            Directory.CreateDirectory(themeDir);
            File.WriteAllText(Path.Combine(themeDir, "theme.json"), Theme(themeDir, @"G:\\author\\video\\2.mp4"));
            string store = Path.Combine(root, "store");

            var loc = new ThemeVideoLocalizer(store, () => Array.Empty<string>());
            Assert.True(loc.Localize(themeDir, turtheme));

            string expected = Path.Combine(store, "4801920", "2.mp4");
            Assert.Equal(clip, File.ReadAllBytes(expected));
            var doc = JsonNode.Parse(File.ReadAllText(Path.Combine(themeDir, "theme.json")))!;
            Assert.Equal(expected, (string?)doc["elements"]![0]!["externalPath"]);
            Assert.False(loc.Localize(themeDir, turtheme)); // idempotent
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void Localize_ClipNowhere_LeavesThemeUnchanged()
    {
        string root = Path.Combine(Path.GetTempPath(), "ot-loc-" + Guid.NewGuid().ToString("N"));
        try
        {
            string themeDir = Path.Combine(root, "abc");
            Directory.CreateDirectory(themeDir);
            string json = Theme(themeDir, @"G:\\author\\video\\2.mp4");
            File.WriteAllText(Path.Combine(themeDir, "theme.json"), json);
            var loc = new ThemeVideoLocalizer(Path.Combine(root, "store"), () => Array.Empty<string>());
            Assert.False(loc.Localize(themeDir, null));
            Assert.Equal(json, File.ReadAllText(Path.Combine(themeDir, "theme.json")));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static byte[] FakeMp4(int width, int height)
    {
        // Minimal moov -> trak -> tkhd (version 0, 92 bytes total) with width/height at payload offset 76/80 (16.16 fixed).
        byte[] tkhd = new byte[92];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(0, 4), (uint)tkhd.Length);
        System.Text.Encoding.ASCII.GetBytes("tkhd").CopyTo(tkhd, 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(8 + 76, 4), (uint)width << 16);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(8 + 80, 4), (uint)height << 16);

        byte[] trak = new byte[8 + tkhd.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(trak.AsSpan(0, 4), (uint)trak.Length);
        System.Text.Encoding.ASCII.GetBytes("trak").CopyTo(trak, 4);
        tkhd.CopyTo(trak, 8);

        byte[] moov = new byte[8 + trak.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(0, 4), (uint)moov.Length);
        System.Text.Encoding.ASCII.GetBytes("moov").CopyTo(moov, 4);
        trak.CopyTo(moov, 8);
        return moov;
    }

    [Fact]
    public void Localize_RejectsClipBuiltForDifferentPanelResolution()
    {
        string root = Path.Combine(Path.GetTempPath(), "ot-loc-dim-" + Guid.NewGuid().ToString("N"));
        try
        {
            string vendor = Path.Combine(root, "TURZX-OW", "video", "320960");
            Directory.CreateDirectory(vendor);
            // Misplaced 480x1920 clip inside 320960 folder
            File.WriteAllBytes(Path.Combine(vendor, "COD.mp4"), FakeMp4(480, 1920));

            string themeDir = Path.Combine(root, "lib", "320960", "COD");
            Directory.CreateDirectory(themeDir);
            string json = "{ \"name\": \"COD\", \"canvas\": { \"width\": 960, \"height\": 320 }, \"elements\": [ { \"kind\": \"video\", \"id\": \"e001\", \"externalPath\": \"D:\\\\author\\\\COD.mp4\" } ] }";
            File.WriteAllText(Path.Combine(themeDir, "theme.json"), json);

            string store = Path.Combine(root, "store");
            var loc = new ThemeVideoLocalizer(store, () => new[] { Path.Combine(root, "TURZX-OW", "video") });
            Assert.False(loc.Localize(themeDir, null));
            Assert.False(File.Exists(Path.Combine(store, "320960", "COD.mp4")));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
