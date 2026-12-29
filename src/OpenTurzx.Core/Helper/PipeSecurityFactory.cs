// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP5: pipe ACL = current user SID + BUILTIN\Administrators only; no Everyone, no anonymous. HLP-I2.
public static class PipeSecurityFactory
{
    // Pure SDDL builder (no pipe is created). Returns the DACL string for the helper pipe.
    public static string CreateSddl(string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);
        return $"D:P(A;;GA;;;{userSid})(A;;GA;;;BA)";
    }
}
