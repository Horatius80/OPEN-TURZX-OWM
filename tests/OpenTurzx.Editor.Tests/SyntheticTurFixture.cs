// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.Turtheme;

namespace OpenTurzx.Editor.Tests;

// Synthetic .turtheme bytes (one ArchBar ring) written with the Core TurthemeWriter. No manufacturer theme.
internal static class SyntheticTurFixture
{
    public static byte[] RingTur(string target = "3.1.1.0")
    {
        var ring = new TurthemeArchBar
        {
            TypeName = "ArchBar",
            Enabled = true,
            AcceptDataList = new List<string>(),
            MData = DataOf("CPULOAD"),
            StartPer = 50,
            TotalAngel = 270,
            ArchWidth = 11,
            Diameter = 100,
            OwnRevert = true,
            Round = true,
            TrBack = true,
            FrontAlpha = 0,
            BackAlpha = 128,
            UseBlock = true,
            SplitBlockWidth = 0,
            SplitBlankWidth = 0,
            UseGradient = true,
            GradientColor = new TurthemeColor(null, 0xFF00FF00L, 0, 0),
        };
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme("Ring", 960, 320, false, 30, new TurthemeItem[] { ring }), ms, target);
        return ms.ToArray();
    }

    private static TurthemeMData DataOf(string dataName) => new()
    {
        DataName = dataName,
        QueueLen = 0,
        ShowUnit = false,
        Content = null,
        DataQueue = new List<string>(),
    };
}
