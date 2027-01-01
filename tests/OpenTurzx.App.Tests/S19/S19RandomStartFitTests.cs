// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Frames;
using Xunit;

namespace OpenTurzx.App.Tests.S19;

// S19 item 3: random-theme-at-start draws from the same per-device listing (W x H and H x W both fit, whatever the rotation).
public sealed class S19RandomStartFitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s19-rnd", Guid.NewGuid().ToString("N"));
    private string Lib => Path.Combine(_dir, "lib");

    public S19RandomStartFitTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "settings"));
        Directory.CreateDirectory(Lib);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void Theme(string id, int w, int h)
    {
        Directory.CreateDirectory(Path.Combine(Lib, id));
        File.WriteAllText(Path.Combine(Lib, id, "theme.json"), $"{{\"schemaVersion\":\"1.0\",\"name\":\"{id}\",\"canvas\":{{\"width\":{w},\"height\":{h}}},\"elements\":[]}}");
    }

    private string? PickedFor(int rotation, string active)
    {
        File.WriteAllText(Path.Combine(_dir, "settings", "devices.json"),
            "{\"devices\":{\"D\":{\"id\":\"D\",\"activeThemeId\":\"" + active + "\",\"randomThemeAtStart\":true,\"rotation\":" + rotation + "}}}");
        var p = new DeviceSessionConfigProvider(Path.Combine(_dir, "settings"), Lib) { BufferSizeLookup = _ => (960, 320) };
        p.Get("D");
        return JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "settings", "devices.json")))!["devices"]!["D"]!["activeThemeId"]!.GetValue<string>();
    }

    [Theory]
    [InlineData(0, 320, 960)]
    [InlineData(0, 960, 320)]
    [InlineData(90, 320, 960)]
    [InlineData(90, 960, 320)]
    public void BothOrientations_AreCandidates_OtherSizesNever(int rotation, int w, int h)
    {
        Theme("fits", w, h); Theme("other", 640, 480); Theme("other2", 480, 640);
        for (int i = 0; i < 12; i++) Assert.Equal("fits", PickedFor(rotation, "other"));
    }
}
