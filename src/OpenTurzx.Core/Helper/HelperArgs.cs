// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP5 (args --pipe-nonce / --parent-pid / --user-sid, pipe name). HLP-I3b.

public sealed record HelperLaunchOptions(string Nonce, int ParentPid, string UserSid);

// Exactly one of Options / Error is set. Error is a stable reason code (spec does not define one; see HLP-I3b notes).
public sealed record HelperArgsResult(HelperLaunchOptions? Options, string? Error);

public static class HelperArgs
{
    private static readonly Regex SidPattern = new(@"\AS-1-[0-9]+(-[0-9]+)+\z", RegexOptions.ECMAScript);
    private static readonly Regex NoncePattern = new(@"\A[0-9a-fA-F]{32}\z", RegexOptions.ECMAScript);
    private static readonly Regex PidPattern = new(@"\A[0-9]{1,10}\z", RegexOptions.ECMAScript);

    // Parses and validates the helper command line. Unknown args, missing args, bad nonce (32 hex chars),
    // non-numeric parent pid and malformed user SID are rejected. Never starts anything.
    public static HelperArgsResult Parse(IReadOnlyList<string> args)
    {
        if (args is null)
        {
            return Fail("args-null");
        }

        string? nonce = null, pid = null, sid = null;
        for (var i = 0; i < args.Count; i += 2)
        {
            var flag = args[i];
            if (i + 1 >= args.Count)
            {
                return Fail("missing-value:" + flag);
            }

            var value = args[i + 1];
            switch (flag)
            {
                case "--pipe-nonce" when nonce is null: nonce = value; break;
                case "--parent-pid" when pid is null: pid = value; break;
                case "--user-sid" when sid is null: sid = value; break;
                default: return Fail("unknown-arg:" + flag);
            }
        }

        if (nonce is null) { return Fail("missing:--pipe-nonce"); }
        if (pid is null) { return Fail("missing:--parent-pid"); }
        if (sid is null) { return Fail("missing:--user-sid"); }
        if (!NoncePattern.IsMatch(nonce)) { return Fail("bad-nonce"); }
        if (!PidPattern.IsMatch(pid) || !int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var parentPid) || parentPid <= 0)
        {
            return Fail("bad-parent-pid");
        }

        if (!SidPattern.IsMatch(sid)) { return Fail("bad-user-sid"); }
        return new HelperArgsResult(new HelperLaunchOptions(nonce, parentPid, sid), null);
    }

    // HLP5: OpenTURZX.Helper.<userSid>.<nonce>
    public static string PipeName(string userSid, string nonce)
    {
        return "OpenTURZX.Helper." + userSid + "." + nonce;
    }

    private static HelperArgsResult Fail(string reason) => new(null, reason);
}
