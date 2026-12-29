// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;

namespace OpenTurzx.Core.Transports;

// S01 0.1 and 6 (X1): transport selection from the USB ID table. Exactly one transport per panel.
// Delegates to UsbIdTable (single source of truth).
public static class TransportFactory
{
    public static TransportChoice Select(int vid, int pid) => UsbIdTable.Resolve(vid, pid);
}
