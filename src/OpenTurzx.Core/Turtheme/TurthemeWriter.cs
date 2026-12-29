// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using static OpenTurzx.Core.Turtheme.NrbfWriter;

namespace OpenTurzx.Core.Turtheme;

/// <summary>Writes a theme as a bare NRBF stream (spec S04 sec 1-3, 5). Supported target versions: 4.1.1.2, 3.1.1.0.</summary>
public static class TurthemeWriter
{
    private const string MsCorlib = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string LibSys = "System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string LibDraw = "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";
    private const string LibBase = "WindowsBase, Version=3.0.0.0, Culture=Neutral, PublicKeyToken=31bf3856ad364e35";
    private const string ListStrName = "System.Collections.Generic.List`1[[System.String, " + MsCorlib + "]]";
    private const string QueueStrName = "System.Collections.Generic.Queue`1[[System.String, " + MsCorlib + "]]";

    private static string P(string n) => "<" + n + ">k__BackingField";

    public static void Write(TurthemeTheme theme, Stream s, string targetVersion = "4.1.1.2")
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(s);
        if (targetVersion != "4.1.1.2" && targetVersion != "3.1.1.0")
            throw new ArgumentException("Unsupported target version: " + targetVersion, nameof(targetVersion));
        bool v4 = targetVersion == "4.1.1.2";
        string itemRef = "UsbMonitorL.GraphItem, UsbMonitorL, Version=" + targetVersion + ", Culture=neutral, PublicKeyToken=null";
        string listName = "System.Collections.Generic.List`1[[" + itemRef + "]]";
        string obsName = "System.Collections.ObjectModel.ObservableCollection`1[[" + itemRef + "]]";
        string monName = "System.Collections.ObjectModel.ObservableCollection`1+SimpleMonitor[[" + itemRef + "]]";

        foreach (TurthemeItem chk in theme.Items)
            if (chk is TurthemeClock)
                throw new NotSupportedException("W-CLOCK: GraphClock is never written (spec S04 sec 5).");

        var c = new NrbfWriter(s);
        c.Header();
        c.Library(2, "UsbMonitorL, Version=" + targetVersion + ", Culture=neutral, PublicKeyToken=null");
        c.Library(3, LibDraw); c.Library(4, LibBase); c.Library(5, LibSys);

        var writers = new List<Action<NrbfWriter, int>>();
        foreach (TurthemeItem it in theme.Items) { TurthemeItem item = it; writers.Add((x, id) => WItem(x, item, id, v4)); }
        int count = theme.Items.Count;

        var tm = new List<Mem>();
        if (!v4) tm.Add(Bo(P("IsChanged"), theme.IsChanged));
        tm.Add(Bo(P("setColor"), theme.SetColor)); tm.Add(Co(P("frontColor"), theme.FrontColor)); tm.Add(Co(P("backColor"), theme.BackColor));
        tm.Add(Bo(P("isVisualTheme"), theme.IsVisualTheme)); tm.Add(Bo(P("isTempTheme"), theme.IsTempTheme)); tm.Add(Bo(P("isAidaTheme"), theme.IsAidaTheme));
        tm.Add(Bo(P("isAidaTransparent"), theme.IsAidaTransparent)); tm.Add(St(P("aidaLoadMark"), theme.AidaLoadMark)); tm.Add(Bo(P("reload"), theme.Reload));
        tm.Add(St(P("name"), theme.Name)); tm.Add(Bo(P("isLanscape"), theme.IsLandscape)); tm.Add(I32(P("width"), theme.Width));
        tm.Add(I32(P("height"), theme.Height)); tm.Add(St(P("themePath"), theme.ThemePath)); tm.Add(Bmp(P("themePic"), theme.ThemePic));
        tm.Add(St(P("videoPath"), theme.VideoPath)); tm.Add(St(P("o_videoPath"), theme.OVideoPath)); tm.Add(St(P("videoTargetPath"), theme.VideoTargetPath));
        tm.Add(St(P("videoName"), theme.VideoName));
        tm.Add(I32(P("FrameRate"), theme.FrameRate));
        tm.Add(Cl(P("GraphList"), obsName, 4, x => x.Class(obsName, 4, false, null,
            Cl("_monitor", monName, 4, y => y.Class(monName, 4, false, null, I32("_busyCount", 0))),
            Sy("Collection`1+items", listName, y => y.Class(listName, 0, true, null,
                Cl("_items", "UsbMonitorL.GraphItem[]", 2, z => z.ObjectArray("UsbMonitorL.GraphItem", 2, Capacity(count), writers)),
                I32("_size", count), I32("_version", count))))));
        c.Class("UsbMonitorL.Theme", 2, false, 1, tm.ToArray());
        c.Finish();
    }

    // List<T> growth: 4, 8, 16, ... (0 for an empty list).
    private static int Capacity(int n)
    {
        if (n == 0) return 0;
        int cap = 4;
        while (cap < n) cap *= 2;
        return cap;
    }

    private static Mem Co(string n, TurthemeColor v) => Sx(n, "System.Drawing.Color", 3, c =>
        c.Class("System.Drawing.Color", 3, false, null,
            St("name", v.Name), I64("value", v.Value), I16("knownColor", v.KnownColor), I16("state", v.State)));

    private static Mem StrList(string n, IReadOnlyList<string>? v) => Sy(n, ListStrName, v is null ? null : c =>
        c.Class(ListStrName, 0, true, null, SA("_items", v, false), I32("_size", v.Count), I32("_version", v.Count)));

    private static Mem Queue(string n, IReadOnlyList<string>? v) => Cl(n, QueueStrName, 5, v is null ? null : c =>
        c.Class(QueueStrName, 5, false, null, SA("_array", v, true), I32("_head", 0), I32("_tail", v.Count % NrbfWriter.Capacity(v.Count, true)),
            I32("_size", v.Count), I32("_version", v.Count)));

    private static Mem Bmp(string n, byte[]? v) => Cl(n, "System.Drawing.Bitmap", 3, v is null ? null : c =>
        c.Class("System.Drawing.Bitmap", 3, false, null, BA("Data", v)));

    private static Mem Font(string n, TurthemeFontConfig? f) => Cl(n, "UsbMonitorL.FontConfig", 2, f is null ? null : c =>
    {
        TurthemeTextAlignment? a = f.Alignment;
        c.Class("UsbMonitorL.FontConfig", 2, false, null,
            Bo(P("isBold"), f.IsBold), St(P("name"), f.Name), I32(P("size"), f.Size), F32(P("interval"), f.Interval),
            Co(P("color"), f.Color), Co(P("GrColor"), f.GrColor), I32(P("GrDirection"), f.GrDirection),
            Cl(P("alignment"), "UsbMonitorL.TextAlignment", 2, a is null ? null : x =>
                x.Class("UsbMonitorL.TextAlignment", 2, false, null, St(P("displayName"), a.DisplayName), I32(P("index"), a.Index))));
    });

    private static Mem MDataM(string n, TurthemeMData? d) => Cl(n, "UsbMonitorL.M_Data", 2, d is null ? null : c =>
        c.Class("UsbMonitorL.M_Data", 2, false, null,
            St(P("content"), d.Content), Queue(P("DataQueue"), d.DataQueue), I32(P("queueLen"), d.QueueLen),
            Bo(P("ShowUnit"), d.ShowUnit), St(P("DataName"), d.DataName), St(P("Sanma_Eng_Name"), d.SanmaEngName),
            St(P("SubName"), d.SubName), St(P("b_DataName"), d.BDataName), St(P("DisplayName"), d.DisplayName),
            F64(P("Rate"), d.Rate), St(P("ValueWithUnit"), d.ValueWithUnit), St("_Value", d.Value), Bo("_IsEnabled", d.IsEnabled)));

    private static Mem Crop(string n, TurthemeTransFormInfo? t) => Cl(n, "UsbMonitorL.TransFormInfo", 2, t is null ? null : c =>
        c.Class("UsbMonitorL.TransFormInfo", 2, false, null, I32(P("ret"), t.Ret), I32(P("rotate"), t.Rotate),
            Sx(P("rect"), "System.Drawing.Rectangle", 3, x =>
                x.Class("System.Drawing.Rectangle", 3, false, null,
                    I32("x", t.Rect.X), I32("y", t.Rect.Y), I32("width", t.Rect.Width), I32("height", t.Rect.Height)))));

    private static Mem[] BaseMembers(TurthemeItem it, string px) => new[]
    {
        StrList(px + P("AcceptDataList"), it.AcceptDataList), Bo(px + P("hide"), it.Hide), Bo(px + P("useGradient"), it.UseGradient),
        Bo(px + P("enabled"), it.Enabled), St(px + P("TypeName"), it.TypeName), St(px + P("SubTypeName"), it.SubTypeName),
        St(px + "_DisplayName", it.DisplayName), I32(px + P("posX"), it.PosX), I32(px + P("posY"), it.PosY),
        Bo(px + P("revert"), it.Revert), Bo(px + P("fahrenheit"), it.Fahrenheit),
        MDataM(px + P("m_data"), it.MData), Font(px + P("fontConfig"), it.FontConfig),
    };

    private static void WItem(NrbfWriter c, TurthemeItem it, int id, bool v4)
    {
        var own = new List<Mem>();
        string cls;
        switch (it)
        {
            case TurthemeGraphItem:
                c.Class("UsbMonitorL.GraphItem", 2, false, id, BaseMembers(it, ""));
                return;
            case TurthemeStatuBar s:
                cls = "UsbMonitorL.GraphStatuBar";
                own.Add(I32(P("direction"), s.Direction)); own.Add(Bo(P("trBack"), s.TrBack));
                own.Add(Bo(P("useGradient"), s.OwnUseGradient)); own.Add(Bo(P("fillBack"), s.FillBack));
                own.Add(I32(P("lineWidth"), s.LineWidth)); own.Add(I32(P("width"), s.Width));
                own.Add(I32(P("height"), s.Height)); own.Add(I32(P("radius"), s.Radius));
                own.Add(Co(P("FrontColor"), s.FrontColor)); if (v4) own.Add(U8(P("FrontAlpha"), s.FrontAlpha));
                own.Add(Co(P("BackColor"), s.BackColor)); if (v4) own.Add(U8(P("BackAlpha"), s.BackAlpha));
                own.Add(Co(P("GradientColor"), s.GradientColor)); own.Add(Bo(P("useSubsection"), s.UseSubsection));
                if (v4) { own.Add(I32(P("SplitBlockWidth"), s.SplitBlockWidth)); own.Add(I32(P("SplitBlankWidth"), s.SplitBlankWidth)); }
                break;
            case TurthemeArchBar a:
                cls = "UsbMonitorL.GraphArchBar";
                own.Add(Bo(P("useBlock"), a.UseBlock)); own.Add(Bo(P("revert"), a.OwnRevert)); own.Add(Bo(P("round"), a.Round));
                own.Add(Bo(P("trBack"), a.TrBack)); own.Add(Bo(P("fillBack"), a.FillBack));
                own.Add(I32(P("archWidth"), a.ArchWidth)); own.Add(I32(P("lineWidth"), a.LineWidth));
                own.Add(I32(P("diameter"), a.Diameter)); own.Add(I32(P("height"), a.Height));
                own.Add(I32(P("startPer"), a.StartPer)); own.Add(I32(P("totalAngel"), a.TotalAngel));
                own.Add(Co(P("FrontColor"), a.FrontColor)); if (v4) own.Add(U8(P("FrontAlpha"), a.FrontAlpha));
                own.Add(Co(P("BackColor"), a.BackColor)); if (v4) own.Add(U8(P("BackAlpha"), a.BackAlpha));
                if (v4)
                {
                    own.Add(I32(P("SplitBlockWidth"), a.SplitBlockWidth)); own.Add(I32(P("SplitBlankWidth"), a.SplitBlankWidth));
                    own.Add(Bo(P("HasRingBorder"), a.HasRingBorder));
                }
                own.Add(Co(P("GradientColor"), a.GradientColor));
                break;
            case TurthemeLine l:
                cls = "UsbMonitorL.GraphLine";
                own.Add(Co(P("LineColor"), l.LineColor)); own.Add(Co(P("FillColor"), l.FillColor));
                own.Add(Co(P("BorderColor"), l.BorderColor)); own.Add(I32(P("lineWidth"), l.LineWidth));
                own.Add(Bo(P("rollDirection"), l.RollDirection)); own.Add(I32("_width", l.Width));
                own.Add(F32(P("maxValue"), l.MaxValue)); own.Add(I32("_height", l.Height));
                own.Add(I32(P("borderWidth"), l.BorderWidth)); own.Add(I32(P("columnWidth"), l.ColumnWidth));
                own.Add(F32(P("coefficient"), l.Coefficient));
                break;
            case TurthemeAnimation m:
                cls = "UsbMonitorL.GraphAnimation";
                own.Add(F64("step", m.Step)); own.Add(F64(P("zoom_rate"), m.ZoomRate)); own.Add(I32("midLevel", m.MidLevel));
                own.Add(Bmp(P("bitmap"), m.Bitmap)); own.Add(Bmp(P("O_bitmap"), m.OBitmap)); own.Add(Bmp(P("S_bitmap"), m.SBitmap));
                own.Add(St(P("videoName"), m.VideoName)); own.Add(Crop(P("crop"), m.Crop));
                own.Add(I32(P("direction"), m.Direction)); own.Add(St(P("FilePath"), m.FilePath));
                own.Add(Bo(P("potritMode"), m.PotritMode)); own.Add(I32(P("ration"), m.Ration));
                own.Add(I32("SWith", m.SWidth)); own.Add(I32("SHeight", m.SHeight));
                break;
            case TurthemeClock:
                throw new NotSupportedException("W-CLOCK: GraphClock is never written (spec S04 sec 5).");
            case TurthemeImage im:
                cls = "UsbMonitorL.GraphImage";
                own.Add(F64("step", im.Step)); own.Add(F64(P("zoom_rate"), im.ZoomRate));
                own.Add(Bmp(P("bitmap"), im.Bitmap)); own.Add(Bmp(P("O_bitmap"), im.OBitmap));
                own.Add(St(P("ImgName"), im.ImgName));
                break;
            default: throw new ArgumentException(it.GetType().Name);
        }
        own.AddRange(BaseMembers(it, "GraphItem+"));
        c.Class(cls, 2, false, id, own.ToArray());
    }
}
