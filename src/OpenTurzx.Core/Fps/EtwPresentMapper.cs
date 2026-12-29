// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;

namespace OpenTurzx.Core.Fps;

// S13 sec 9 PL3: maps one ETW event (provider, numeric ids, payload by field name) to RawPresent.
// Pure: no TraceEvent types. Single id table (numeric ids only, never display names).
public static class EtwPresentMapper
{
    private const string Dxgi = "Microsoft-Windows-DXGI";
    private const string D3d9 = "Microsoft-Windows-D3D9";
    private const string DxgKrnl = "Microsoft-Windows-DxgKrnl";

    public static RawPresent? Map(string provider, int eventId, int task, int opcode, double timestampMs, int pid, int tid, Func<string, object?> payload)
    {
        if (provider is null || payload is null)
        {
            return null;
        }

        try
        {
            if (Is(provider, Dxgi))
            {
                return eventId switch
                {
                    42 or 55 => new RawPresent(PresentLayer.Dxgi, timestampMs, pid, tid, ToLong(payload("pIDXGISwapChain")), RawPresentKind.Start),
                    43 or 56 => new RawPresent(PresentLayer.Dxgi, timestampMs, pid, tid, 0, RawPresentKind.Stop, null, IsFailed(payload("Result"))),
                    _ => null,
                };
            }

            if (Is(provider, D3d9))
            {
                if (task != 1)
                {
                    return null;
                }

                var sc = ToLong(payload("pSwapchain"));
                return opcode switch
                {
                    1 => new RawPresent(PresentLayer.D3d9, timestampMs, pid, tid, sc, RawPresentKind.Start),
                    2 => new RawPresent(PresentLayer.D3d9, timestampMs, pid, tid, sc, RawPresentKind.Stop, null, IsFailed(payload("Result"))),
                    _ => null,
                };
            }

            if (Is(provider, DxgKrnl))
            {
                return eventId switch
                {
                    171 => new RawPresent(PresentLayer.DxgKrnl, timestampMs, pid, tid, ToLong(payload("Token")), RawPresentKind.Kernel),
                    184 => new RawPresent(PresentLayer.DxgKrnl, timestampMs, pid, tid, ToLong(payload("hContext")), RawPresentKind.Kernel),
                    215 => new RawPresent(PresentLayer.DxgKrnl, timestampMs, pid, tid, 0, RawPresentKind.ModeOnly, ModeOf(ToLong(payload("Model")))),
                    _ => null,
                };
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // UNVERIFIED model map (S13 sec 9).
    private static string ModeOf(long model) => model switch
    {
        8 or 9 => "flip",
        1 or 2 or 3 or 4 or 6 or 7 => "composed",
        _ => "unknown",
    };

    private static bool IsFailed(object? result) => unchecked((int)ToLong(result)) < 0;

    private static long ToLong(object? v)
    {
        try
        {
            return v switch
            {
                null => 0L,
                long l => l,
                int i => i,
                uint u => u,
                ulong ul => unchecked((long)ul),
                IntPtr p => (long)p,
                UIntPtr up => unchecked((long)(ulong)up),
                short s => s,
                ushort us => us,
                byte b => b,
                sbyte sb => sb,
                _ => Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture),
            };
        }
        catch (Exception)
        {
            return 0L;
        }
    }
}
