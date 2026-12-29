// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Logging;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T126: OPENTURZX_LOG_LEVEL parser (error|warn|info|debug, case-insensitive, trimmed; else Info).
public sealed class LogLevelEnvParseTests
{
    [Theory]
    [InlineData(null, LogLevel.Info)]
    [InlineData("", LogLevel.Info)]
    [InlineData("DEBUG", LogLevel.Debug)]
    [InlineData(" debug ", LogLevel.Debug)]
    [InlineData("warn", LogLevel.Warn)]
    [InlineData("Error", LogLevel.Error)]
    [InlineData("info", LogLevel.Info)]
    [InlineData("verbose", LogLevel.Info)]
    public void ParseLogLevel_maps_value(string? input, LogLevel expected)
        => Assert.Equal(expected, DeviceRuntimeComposer.ParseLogLevel(input));
}
