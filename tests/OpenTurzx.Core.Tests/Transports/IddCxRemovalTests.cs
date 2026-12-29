// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// UD:124 / PM X-022 / docs/TEST-PACK.md row 62: the IddCx monitor-mode code
// (no monitor mode, no driver) must stay removed from OpenTurzx.Core.
public sealed class IddCxRemovalTests
{
    private static readonly string[] ForbiddenExactNames =
    {
        "PnpDevice",
        "IPnpEnumerator",
        "IDriverStore",
    };

    [Fact]
    public void Core_assembly_exposes_at_least_one_type()
    {
        var types = typeof(UsbIdTable).Assembly.GetTypes();

        Assert.NotEmpty(types);
    }

    [Fact]
    public void Core_assembly_has_no_IddCx_named_type()
    {
        var names = typeof(UsbIdTable).Assembly.GetTypes()
            .Select(t => t.Name)
            .Where(n => n.IndexOf("IddCx", StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();

        Assert.Empty(names);
    }

    [Fact]
    public void Core_assembly_has_no_PnpDevice_IPnpEnumerator_or_IDriverStore_type()
    {
        var names = typeof(UsbIdTable).Assembly.GetTypes()
            .Select(t => t.Name)
            .Where(n => ForbiddenExactNames.Contains(n, StringComparer.Ordinal))
            .ToList();

        Assert.Empty(names);
    }
}
