// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Logging;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

public sealed class RandomThemeLogT1264Tests
{
    [Fact]
    public void RandomThemeAtStart_Failure_IsLoggedWithTypeOnly()
    {
        string root = Path.Combine(Path.GetTempPath(), "t1264-" + Guid.NewGuid().ToString("N"));
        string settings = Path.Combine(root, "settings");
        string library = Path.Combine(root, "library");
        string logDir = Path.Combine(root, "logs");
        Directory.CreateDirectory(settings);
        Directory.CreateDirectory(library);
        try
        {
            File.WriteAllText(Path.Combine(settings, "devices.json"),
                "{\"devices\":{\"DEV-1\":{\"id\":\"DEV-1\",\"randomThemeAtStart\":true}}}");
            using (var log = new RollingLog(new RollingLogOptions { Directory = logDir }))
            {
                var provider = new DeviceSessionConfigProvider(settings, library, log);
                provider.BufferSizeLookup = _ => throw new InvalidOperationException("secret detail");
                provider.Get("DEV-1");
            }

            string text = string.Concat(Directory.GetFiles(logDir).Select(File.ReadAllText));
            Assert.Contains("random theme at start: InvalidOperationException", text);
            Assert.DoesNotContain("secret detail", text);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
