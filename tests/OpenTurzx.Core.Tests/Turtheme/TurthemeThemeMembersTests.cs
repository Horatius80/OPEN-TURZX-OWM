// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Turtheme;

/// <summary>
/// RED tests for spec S04 sec 3 (Theme members) and sec 5 (version differences and defaults).
/// Partial with TurthemeReaderTests to reuse its private NRBF fixture helpers (Ctx, Mem, WriteClassId, Col, PngBytes).
/// </summary>
public partial class TurthemeReaderTests
{
    private static Mem[] ThemeMembersWithNew(bool withIsChanged)
    {
        var tm = new List<Mem>();
        if (withIsChanged) tm.Add(Bo(P("IsChanged"), true));
        tm.Add(Bo(P("setColor"), true));
        tm.Add(Co(P("frontColor"), Col(0xFF112233, "Front")));
        tm.Add(Co(P("backColor"), Col(0x80AABBCC, "Back")));
        tm.Add(Bo(P("isVisualTheme"), true));
        tm.Add(Bo(P("isTempTheme"), true));
        tm.Add(Bo(P("isAidaTheme"), true));
        tm.Add(Bo(P("isAidaTransparent"), true));
        tm.Add(St(P("aidaLoadMark"), "aida-mark"));
        tm.Add(Bo(P("reload"), true));
        tm.Add(St(P("themePath"), "themes/alpha"));
        tm.Add(Bmp(P("themePic"), PngBytes));
        tm.Add(St(P("videoPath"), "vid/in.mp4"));
        tm.Add(St(P("o_videoPath"), "vid/o.mp4"));
        tm.Add(St(P("videoTargetPath"), "vid/t.mp4"));
        tm.Add(St(P("videoName"), "clip"));
        return tm.ToArray();
    }

    // Builds a .turtheme stream: header, libraries, Theme record with the given extra members, name/size/landscape/FrameRate, empty GraphList.
    private static byte[] BuildThemeMembersFile(string ver, Mem[] extra)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, new UTF8Encoding(false));
        var c = new Ctx { W = w, Ver = ver };
        w.Write((byte)0); w.Write(1); w.Write(-1); w.Write(1); w.Write(0);
        Library(w, 2, "UsbMonitorL, Version=" + ver + ", Culture=neutral, PublicKeyToken=null");
        Library(w, 3, LibDraw); Library(w, 4, LibBase); Library(w, 5, LibSys);

        var tm = new List<Mem>(extra);
        tm.Add(St(P("name"), "NonDefault")); tm.Add(Bo(P("isLanscape"), true));
        tm.Add(I32(P("width"), 480)); tm.Add(I32(P("height"), 1920));
        tm.Add(I32(P("FrameRate"), 25));
        tm.Add(Cl(P("GraphList"), ObsNameV(ver), 4, x => WriteClass(x, ObsNameV(ver), 4, false,
            Cl("_monitor", MonitorNameV(ver), 4, y => WriteClass(y, MonitorNameV(ver), 4, false, I32("_busyCount", 0))),
            Sy("Collection`1+items", ListNameV(ver), y => WriteClass(y, ListNameV(ver), 0, true,
                Cl("_items", "UsbMonitorL.GraphItem[]", 2, z => WItemArray(z, Array.Empty<TurthemeItem>())),
                I32("_size", 0), I32("_version", 0))))));
        WriteClassId(c, "UsbMonitorL.Theme", 2, false, 1, tm.ToArray());
        while (c.Pending.Count > 0) c.Pending.Dequeue()(c);
        w.Write((byte)11);
        w.Flush();
        return ms.ToArray();
    }

    // Asserts every sec 3 member (except IsChanged, passed in) equals the fixture value written by ThemeMembersWithNew.
    private static void AssertNewMemberValues(TurthemeTheme t, bool isChanged)
    {
        Assert.Equal(isChanged, t.IsChanged);
        Assert.True(t.SetColor, "setColor");
        Assert.Equal(Col(0xFF112233, "Front"), t.FrontColor);
        Assert.Equal(Col(0x80AABBCC, "Back"), t.BackColor);
        Assert.True(t.IsVisualTheme, "isVisualTheme");
        Assert.True(t.IsTempTheme, "isTempTheme");
        Assert.True(t.IsAidaTheme, "isAidaTheme");
        Assert.True(t.IsAidaTransparent, "isAidaTransparent");
        Assert.Equal("aida-mark", t.AidaLoadMark);
        Assert.True(t.Reload, "reload");
        Assert.Equal("themes/alpha", t.ThemePath);
        Assert.Equal(PngBytes, t.ThemePic);
        Assert.Equal("vid/in.mp4", t.VideoPath);
        Assert.Equal("vid/o.mp4", t.OVideoPath);
        Assert.Equal("vid/t.mp4", t.VideoTargetPath);
        Assert.Equal("clip", t.VideoName);
    }

    [Fact]
    public void S04_Sec3_Theme_members_read_non_default_values_3_1_1_0()
    {
        // (1) Every sec 3 Theme member carries a non-default fixture value and must read back equal.
        byte[] data = BuildThemeMembersFile("3.1.1.0", ThemeMembersWithNew(true));
        TurthemeTheme t = ReadBytes(data);
        Assert.Equal("NonDefault", t.Name);
        AssertNewMemberValues(t, isChanged: true);
    }

    [Fact]
    public void S04_Sec3_Theme_members_write_read_round_trip_keeps_values()
    {
        // (2) Writer (target 4.1.1.2, no IsChanged) then reader: every member written by the model must survive.
        var model = new TurthemeTheme("NonDefault", 480, 1920, true, 25, Array.Empty<TurthemeItem>())
        {
            IsChanged = false,
            SetColor = true,
            FrontColor = Col(0xFF112233, "Front"),
            BackColor = Col(0x80AABBCC, "Back"),
            IsVisualTheme = true,
            IsTempTheme = true,
            IsAidaTheme = true,
            IsAidaTransparent = true,
            AidaLoadMark = "aida-mark",
            Reload = true,
            ThemePath = "themes/alpha",
            ThemePic = PngBytes,
            VideoPath = "vid/in.mp4",
            OVideoPath = "vid/o.mp4",
            VideoTargetPath = "vid/t.mp4",
            VideoName = "clip",
        };
        using var ms = new MemoryStream();
        TurthemeWriter.Write(model, ms);
        ms.Position = 0;
        TurthemeTheme back = TurthemeReader.Read(ms);
        Assert.Equal("NonDefault", back.Name);
        AssertNewMemberValues(back, isChanged: false);
    }

    [Fact]
    public void S04_Sec5_Theme_members_absent_in_4_1_1_2_take_IsChanged_false_and_keep_others()
    {
        // (3a) 4.1.1.2 has no IsChanged (sec 5): reads as default false; the other members are present and must read back.
        byte[] data = BuildThemeMembersFile("4.1.1.2", ThemeMembersWithNew(false));
        TurthemeTheme t = ReadBytes(data);
        Assert.False(t.IsChanged, "IsChanged absent in 4.1.1.2 must default to false");
        AssertNewMemberValues(t, isChanged: false);
    }

    [Fact]
    public void S04_Sec5_Theme_members_absent_take_sec5_defaults_3_1_1_0_and_4_1_1_2()
    {
        // (3b) Members missing from the stream take the sec 5 defaults: bool false, Color all-zero, string/byte[] null.
        foreach (string ver in new[] { "3.1.1.0", "4.1.1.2" })
        {
            byte[] data = BuildThemeMembersFile(ver, Array.Empty<Mem>());
            TurthemeTheme t = ReadBytes(data);
            Assert.Equal("NonDefault", t.Name);
            Assert.False(t.IsChanged, ver + " IsChanged");
            Assert.False(t.SetColor, ver + " setColor");
            Assert.Equal(default(TurthemeColor), t.FrontColor);
            Assert.Equal(default(TurthemeColor), t.BackColor);
            Assert.False(t.IsVisualTheme, ver + " isVisualTheme");
            Assert.False(t.IsTempTheme, ver + " isTempTheme");
            Assert.False(t.IsAidaTheme, ver + " isAidaTheme");
            Assert.False(t.IsAidaTransparent, ver + " isAidaTransparent");
            Assert.Null(t.AidaLoadMark);
            Assert.False(t.Reload, ver + " reload");
            Assert.Null(t.ThemePath);
            Assert.Null(t.ThemePic);
            Assert.Null(t.VideoPath);
            Assert.Null(t.OVideoPath);
            Assert.Null(t.VideoTargetPath);
            Assert.Null(t.VideoName);
        }
    }
}
