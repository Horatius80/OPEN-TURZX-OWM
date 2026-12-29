// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Turtheme;

public partial class TurthemeReaderTests
{
    [Fact]
    public void T01_Read_minimal()
    {
        byte[] data = BuildMinimalTheme("Test Theme", 960, 320, false, 24);

        using var ms = new MemoryStream(data);
        TurthemeTheme theme = TurthemeReader.Read(ms);

        Assert.NotNull(theme);
        Assert.Equal("Test Theme", theme.Name);
        Assert.Equal(960, theme.Width);
        Assert.Equal(320, theme.Height);
        Assert.False(theme.IsLandscape);
        Assert.Equal(24, theme.FrameRate);
        Assert.NotNull(theme.Items);
        Assert.Empty(theme.Items);
    }

    // ---- T08-T11: robustness (spec S04 sec 6, 7) ----

    private static TurthemeTheme ReadBytes(byte[] data)
    {
        using var ms = new MemoryStream(data);
        return TurthemeReader.Read(ms);
    }

    private static void AssertSame(TurthemeTheme expected, TurthemeTheme actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.IsLandscape, actual.IsLandscape);
        Assert.Equal(expected.FrameRate, actual.FrameRate);
        Assert.Equal(expected.Items.Count, actual.Items.Count);
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0); b.CopyTo(r, a.Length);
        return r;
    }

    [Fact]
    public void T08_TrailingZeroBytes_ignored()
    {
        byte[] plain = BuildMinimalTheme("Test Theme", 960, 320, false, 24);
        TurthemeTheme expected = ReadBytes(plain);
        TurthemeTheme actual = ReadBytes(Concat(plain, new byte[4096]));
        Assert.Equal("Test Theme", actual.Name);
        AssertSame(expected, actual);
    }

    [Fact]
    public void T08_TrailingNonZeroBytes_ignored()
    {
        byte[] plain = BuildMinimalTheme("Test Theme", 960, 320, false, 24);
        var junk = new byte[16];
        for (int i = 0; i < junk.Length; i++) junk[i] = (byte)(0xA0 + i);
        TurthemeTheme expected = ReadBytes(plain);
        TurthemeTheme actual = ReadBytes(Concat(plain, junk));
        Assert.Equal(960, actual.Width);
        AssertSame(expected, actual);
    }

    private static int IndexOf(byte[] data, string needle)
    {
        byte[] n = Encoding.UTF8.GetBytes(needle);
        for (int i = 0; i + n.Length <= data.Length; i++)
        {
            int j = 0;
            while (j < n.Length && data[i + j] == n[j]) j++;
            if (j == n.Length) return i;
        }
        throw new InvalidOperationException("needle not in fixture: " + needle);
    }

    private static int CutOffset(byte[] data, string key) => key switch
    {
        "empty" => 0,
        "1" => 1,
        "5" => 5,
        "16" => 16,
        "17" => 17,
        "inside-library" => IndexOf(data, "UsbMonitorL, Version") + 4,
        "inside-string" => IndexOf(data, "Test Theme") + 4,
        "inside-array" => IndexOf(data, "UsbMonitorL.GraphItem[]") + 6,
        "before-end" => data.Length - 2,
        "one-short" => data.Length - 1,
        _ => throw new ArgumentException(key),
    };

    [Theory]
    [InlineData("empty")]
    [InlineData("1")]
    [InlineData("5")]
    [InlineData("16")]
    [InlineData("17")]
    [InlineData("inside-library")]
    [InlineData("inside-string")]
    [InlineData("inside-array")]
    [InlineData("before-end")]
    [InlineData("one-short")]
    public void T09_Truncated_rejected_quickly(string key)
    {
        byte[] full = BuildMinimalTheme("Test Theme", 960, 320, false, 24);
        int cut = CutOffset(full, key);
        Assert.InRange(cut, 0, full.Length - 1);
        byte[] part = full.AsSpan(0, cut).ToArray();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = Record.Exception(() => ReadBytes(part));
        sw.Stop();

        Assert.NotNull(ex);
        Assert.IsAssignableFrom<InvalidDataException>(ex);
        Assert.True(sw.ElapsedMilliseconds < 1000, "took " + sw.ElapsedMilliseconds + " ms");
    }

    private static byte[] Raw(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, new UTF8Encoding(false));
        w.Write((byte)0); w.Write(1); w.Write(-1); w.Write(1); w.Write(0);
        body(w);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] NestedClasses(int depth)
    {
        return Raw(w =>
        {
            Library(w, 2, LibMain);
            for (int i = 0; i < depth; i++)
            {
                w.Write((byte)5); w.Write(i + 1); Lps(w, "UsbMonitorL.Theme"); w.Write(1);
                Lps(w, "a");
                w.Write((byte)4); // BinaryType.Class
                Lps(w, "UsbMonitorL.Theme"); w.Write(2);
                w.Write(2);
            }
            w.Write((byte)10);
            w.Write((byte)11);
        });
    }

    public static IEnumerable<object[]> MalformedCases()
    {
        byte[] good = BuildMinimalTheme("Test Theme", 960, 320, false, 24);

        byte[] wrongFirst = (byte[])good.Clone(); wrongFirst[0] = 5;
        byte[] wrongRoot = (byte[])good.Clone(); wrongRoot[1] = 2;
        byte[] unknownRecord = (byte[])good.Clone(); unknownRecord[17] = 0xEE;

        yield return new object[] { "wrong-first-byte", wrongFirst };
        yield return new object[] { "root-id-2", wrongRoot };
        yield return new object[] { "unknown-record-0xEE", unknownRecord };
        yield return new object[] { "string-length-beyond-stream", Raw(w =>
        {
            w.Write((byte)12); w.Write(2);
            w.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }); // varint 2^31-1
            w.Write(new byte[] { 0x41, 0x42 });
        }) };
        yield return new object[] { "array-length-int-max", Raw(w =>
        {
            w.Write((byte)15); w.Write(1); w.Write(int.MaxValue); w.Write((byte)2); // ArraySinglePrimitive of byte
            w.Write(new byte[16]);
            w.Write((byte)11);
        }) };
        yield return new object[] { "nesting-depth-10000", NestedClasses(10000) };
        yield return new object[] { "member-reference-missing-id", Raw(w =>
        {
            Library(w, 2, LibMain);
            w.Write((byte)5); w.Write(1); Lps(w, "UsbMonitorL.Theme"); w.Write(1);
            Lps(w, "<name>k__BackingField");
            w.Write((byte)1); // BinaryType.String
            w.Write(2);
            w.Write((byte)9); w.Write(999); // MemberReference to missing id
            w.Write((byte)11);
        }) };
    }

    [Theory]
    [MemberData(nameof(MalformedCases))]
    public void T10_Malformed_rejected(string label, byte[] data)
    {
        Assert.False(string.IsNullOrEmpty(label));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var ex = Record.Exception(() => ReadBytes(data));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.NotNull(ex);
        Assert.IsAssignableFrom<InvalidDataException>(ex);
        Assert.True(allocated < 64L * 1024 * 1024, label + " allocated " + allocated);
    }

    private const string LibSystem = "System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string LibEvil = "Evil.Assembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

    [Theory]
    [InlineData("System.Diagnostics.Process", LibSystem)]
    [InlineData("Evil.Payload", LibEvil)]
    [InlineData("UsbMonitorL.Theme", LibEvil)]
    public void T11_NotAllowlisted_rejected(string className, string library)
    {
        byte[] data = BuildMinimalTheme("Test Theme", 960, 320, false, 24, className, library);
        var ex = Record.Exception(() => ReadBytes(data));
        Assert.NotNull(ex);
        Assert.IsAssignableFrom<InvalidDataException>(ex);
    }

    [Fact]
    public void T11_Allowlisted_UsbMonitorL_accepted_any_version()
    {
        string lib = "UsbMonitorL, Version=1.1.0.0, Culture=neutral, PublicKeyToken=null";
        TurthemeTheme theme = ReadBytes(BuildMinimalTheme("Old Ver", 480, 1920, true, 0, "UsbMonitorL.Theme", lib));
        Assert.Equal("Old Ver", theme.Name);
        Assert.Equal(480, theme.Width);
        Assert.Equal(1920, theme.Height);
        Assert.True(theme.IsLandscape);
        Assert.Empty(theme.Items);
    }

    [Fact]
    public void T11_Legacy_lcd207_Theme_accepted_and_mapped()
    {
        string lib = "lcd207, Version=1.1.0.0, Culture=neutral, PublicKeyToken=null";
        TurthemeTheme theme = ReadBytes(BuildMinimalTheme("Legacy", 960, 320, false, 20, "lcd207.Theme", lib));
        Assert.Equal("Legacy", theme.Name);
        Assert.Equal(960, theme.Width);
        Assert.Equal(320, theme.Height);
        Assert.Equal(20, theme.FrameRate);
        Assert.NotNull(theme.Items);
    }

    // ---- in-memory NRBF fixture builder (spec S04 sec 1-3) ----

    private const string Ver = "4.1.1.2";
    private const string LibMain = "UsbMonitorL, Version=" + Ver + ", Culture=neutral, PublicKeyToken=null";
    private const string LibDraw = "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";
    private const string LibBase = "WindowsBase, Version=3.0.0.0, Culture=Neutral, PublicKeyToken=31bf3856ad364e35";
    private const string GraphItemRef = "UsbMonitorL.GraphItem, UsbMonitorL, Version=" + Ver + ", Culture=neutral, PublicKeyToken=null";
    private const string ListName = "System.Collections.Generic.List`1[[" + GraphItemRef + "]]";
    private const string ObsName = "System.Collections.ObjectModel.ObservableCollection`1[[" + GraphItemRef + "]]";
    private const string MonitorName = "System.Collections.ObjectModel.ObservableCollection`1+SimpleMonitor[[" + GraphItemRef + "]]";

    private enum T { Bool, I32, Str, Color, Bitmap, Obs }

    private static byte[] BuildMinimalTheme(string name, int width, int height, bool landscape, int frameRate,
        string themeClass = "UsbMonitorL.Theme", string libMain = LibMain)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, new UTF8Encoding(false));

        // SerializedStreamHeader (17 bytes)
        w.Write((byte)0); w.Write(1); w.Write(-1); w.Write(1); w.Write(0);

        // BinaryLibrary records: 2 = UsbMonitorL, 3 = System.Drawing, 4 = WindowsBase
        Library(w, 2, libMain);
        Library(w, 3, LibDraw);
        Library(w, 4, LibBase);

        // Theme, 21 members (4.1.1.2, no IsChanged)
        (string, T)[] members =
        {
            ("<setColor>k__BackingField", T.Bool), ("<frontColor>k__BackingField", T.Color), ("<backColor>k__BackingField", T.Color),
            ("<isVisualTheme>k__BackingField", T.Bool), ("<isTempTheme>k__BackingField", T.Bool), ("<isAidaTheme>k__BackingField", T.Bool),
            ("<isAidaTransparent>k__BackingField", T.Bool), ("<aidaLoadMark>k__BackingField", T.Str), ("<reload>k__BackingField", T.Bool),
            ("<name>k__BackingField", T.Str), ("<isLanscape>k__BackingField", T.Bool), ("<width>k__BackingField", T.I32),
            ("<height>k__BackingField", T.I32), ("<themePath>k__BackingField", T.Str), ("<themePic>k__BackingField", T.Bitmap),
            ("<videoPath>k__BackingField", T.Str), ("<o_videoPath>k__BackingField", T.Str), ("<videoTargetPath>k__BackingField", T.Str),
            ("<videoName>k__BackingField", T.Str), ("<FrameRate>k__BackingField", T.I32), ("<GraphList>k__BackingField", T.Obs),
        };
        Assert.Equal(21, members.Length);

        w.Write((byte)5); w.Write(1); Lps(w, themeClass); w.Write(members.Length);
        foreach (var (n, _) in members) Lps(w, n);
        foreach (var (_, t) in members) w.Write(BinaryType(t));
        foreach (var (_, t) in members) AdditionalInfo(w, t);
        w.Write(2); // library id of Theme

        int nextStringId = 100;
        foreach (var (n, t) in members)
        {
            switch (n)
            {
                case "<name>k__BackingField": w.Write((byte)6); w.Write(nextStringId++); Lps(w, name); break;
                case "<isLanscape>k__BackingField": w.Write(landscape); break;
                case "<width>k__BackingField": w.Write(width); break;
                case "<height>k__BackingField": w.Write(height); break;
                case "<FrameRate>k__BackingField": w.Write(frameRate); break;
                case "<GraphList>k__BackingField": EmptyGraphList(w); break;
                default:
                    if (t == T.Bool) w.Write(false);
                    else if (t == T.I32) w.Write(0);
                    else w.Write((byte)10); // ObjectNull
                    break;
            }
        }

        w.Write((byte)11); // MessageEnd
        w.Flush();
        return ms.ToArray();
    }

    private static void EmptyGraphList(BinaryWriter w)
    {
        // ObservableCollection: _monitor (Class SimpleMonitor), Collection`1+items (SystemClass List)
        w.Write((byte)5); w.Write(5); Lps(w, ObsName); w.Write(2);
        Lps(w, "_monitor"); Lps(w, "Collection`1+items");
        w.Write((byte)4); w.Write((byte)3);
        Lps(w, MonitorName); w.Write(4);
        Lps(w, ListName);
        w.Write(4); // WindowsBase library id
        w.Write((byte)10); // _monitor = null

        // List<GraphItem>: SystemClassWithMembersAndTypes; _items null, _size 0, _version 0
        w.Write((byte)4); w.Write(6); Lps(w, ListName); w.Write(3);
        Lps(w, "_items"); Lps(w, "_size"); Lps(w, "_version");
        w.Write((byte)4); w.Write((byte)0); w.Write((byte)0);
        Lps(w, "UsbMonitorL.GraphItem[]"); w.Write(2);
        w.Write((byte)8); w.Write((byte)8);
        w.Write((byte)10); // _items = null
        w.Write(0); w.Write(0);
    }

    // BinaryType: 0 Primitive, 1 String, 4 Class
    private static byte BinaryType(T t) => t switch
    {
        T.Bool or T.I32 => 0,
        T.Str => 1,
        _ => 4,
    };

    private static void AdditionalInfo(BinaryWriter w, T t)
    {
        switch (t)
        {
            case T.Bool: w.Write((byte)1); break;
            case T.I32: w.Write((byte)8); break;
            case T.Str: break;
            case T.Color: Lps(w, "System.Drawing.Color"); w.Write(3); break;
            case T.Bitmap: Lps(w, "System.Drawing.Bitmap"); w.Write(3); break;
            case T.Obs: Lps(w, ObsName); w.Write(4); break;
        }
    }

    private static void Library(BinaryWriter w, int id, string name)
    {
        w.Write((byte)12); w.Write(id); Lps(w, name);
    }

    private static void Lps(BinaryWriter w, string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        int len = b.Length;
        while (len >= 0x80) { w.Write((byte)(len | 0x80)); len >>= 7; }
        w.Write((byte)len);
        w.Write(b);
    }

    // ---- T02 / T06: items and per-version shapes (spec S04 sec 3-5, 7) ----

    private enum K { Bool, U8, I16, I32, I64, F32, F64, Str, Class, SysClass, StrArr, ByteArr, ObjArr }

    // Ids (rule 4): root 1; libraries 2-5 up front; every other id comes from one counter.
    // ForcedId hands an id reserved by a MemberReference (9) to the deferred record body.
    private sealed class Ctx
    {
        public BinaryWriter W = null!;
        public string Ver = "";
        public int Next = 6;
        public int? ForcedId;
        public Queue<Action<Ctx>> Pending = new();
        public Dictionary<string, int> Defined = new(StringComparer.Ordinal);  // class name -> defining id (negative for structs)
        public Dictionary<string, int> Strings = new(StringComparer.Ordinal);  // string value -> id of its record 6 (per file)
        public int Alloc() => Next++;
    }

    private sealed record Mem(string Name, K Kind, Action<Ctx> Write, string? Cls = null, int Lib = 0);

    private const string MsCorlib = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string LibSys = "System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    private const string ListStrName = "System.Collections.Generic.List`1[[System.String, " + MsCorlib + "]]";
    private const string QueueStrName = "System.Collections.Generic.Queue`1[[System.String, " + MsCorlib + "]]";

    private static string P(string n) => "<" + n + ">k__BackingField";
    private static string ItemRef(string v) => "UsbMonitorL.GraphItem, UsbMonitorL, Version=" + v + ", Culture=neutral, PublicKeyToken=null";
    private static string ListNameV(string v) => "System.Collections.Generic.List`1[[" + ItemRef(v) + "]]";
    private static string ObsNameV(string v) => "System.Collections.ObjectModel.ObservableCollection`1[[" + ItemRef(v) + "]]";
    private static string MonitorNameV(string v) => "System.Collections.ObjectModel.ObservableCollection`1+SimpleMonitor[[" + ItemRef(v) + "]]";

    private static Mem Bo(string n, bool v) => new(n, K.Bool, c => c.W.Write(v));
    private static Mem U8(string n, byte v) => new(n, K.U8, c => c.W.Write(v));
    private static Mem I16(string n, short v) => new(n, K.I16, c => c.W.Write(v));
    private static Mem I32(string n, int v) => new(n, K.I32, c => c.W.Write(v));
    private static Mem I64(string n, long v) => new(n, K.I64, c => c.W.Write(v));
    private static Mem F32(string n, float v) => new(n, K.F32, c => c.W.Write(v));
    private static Mem F64(string n, double v) => new(n, K.F64, c => c.W.Write(v));
    private static Mem St(string n, string? v) => new(n, K.Str, c => WStr(c, v));
    // Non-struct object member (rules 1, 3): null is ObjectNull (10); otherwise a deferred record.
    private static Mem Cl(string n, string cls, int lib, Action<Ctx>? w) =>
        new(n, K.Class, c => Obj(c, w), cls, lib);
    private static Mem Sy(string n, string cls, Action<Ctx>? w) =>
        new(n, K.SysClass, c => Obj(c, w), cls);
    // Struct (System.Drawing.Color, Rectangle): written inline with a negative id (rule 5).
    private static Mem Sx(string n, string cls, int lib, Action<Ctx> body) =>
        new(n, K.Class, c => { c.ForcedId = -c.Alloc(); body(c); }, cls, lib);

    private static void Obj(Ctx c, Action<Ctx>? body)
    {
        if (body is null) { c.W.Write((byte)10); return; }
        Defer(c, body);
    }

    // MemberReference (9) now; the record is written after the current record completes (FIFO, rule 3).
    private static void Defer(Ctx c, Action<Ctx> body)
    {
        int id = c.Alloc();
        c.W.Write((byte)9); c.W.Write(id);
        c.Pending.Enqueue(x => { x.ForcedId = id; body(x); });
    }

    private static int TakeId(Ctx c)
    {
        int id = c.ForcedId ?? c.Alloc();
        c.ForcedId = null;
        return id;
    }

    // Null runs (sec 2): one null is 10; two or more are 13 with a byte count (max 255 per record).
    private static void WNulls(BinaryWriter w, int n)
    {
        while (n > 0)
        {
            int k = Math.Min(n, 255);
            if (k == 1) w.Write((byte)10);
            else { w.Write((byte)13); w.Write((byte)k); }
            n -= k;
        }
    }

    // Capacity (rule 8): 0 for an empty List, else 4, 8, 16, ... >= count; Queue never below 4.
    private static int Capacity(int count, bool queue)
    {
        if (count == 0 && !queue) return 0;
        int cap = 4;
        while (cap < count) cap *= 2;
        return cap;
    }

    // Strings (rules 1, 2): first use is inline record 6; an equal later value is MemberReference 9; null is 10.
    private static void WStr(Ctx c, string? v)
    {
        BinaryWriter w = c.W;
        if (v is null) { w.Write((byte)10); return; }
        if (c.Strings.TryGetValue(v, out int known)) { w.Write((byte)9); w.Write(known); return; }
        int id = c.Alloc();
        c.Strings[v] = id;
        w.Write((byte)6); w.Write(id); Lps(w, v);
    }

    // ArraySingleString (17): member is 9, array deferred; unused slots are null runs.
    private static void WStrArr(Ctx c, IReadOnlyList<string> v, bool queue)
    {
        Defer(c, x =>
        {
            int id = TakeId(x);
            int cap = Capacity(v.Count, queue);
            x.W.Write((byte)17); x.W.Write(id); x.W.Write(cap);
            foreach (string s in v) WStr(x, s);
            WNulls(x.W, cap - v.Count);
        });
    }

    private static byte Bt(K k) => k switch
    {
        K.Str => 1, K.SysClass => 3, K.Class => 4, K.StrArr => 6, K.ByteArr => 7, K.ObjArr => 2, _ => 0,
    };

    private static void WriteClass(Ctx c, string name, int lib, bool sys, params Mem[] ms) =>
        WriteClassId(c, name, lib, sys, null, ms);

    // Class records (sec 2): first instance is 5 (4 for System classes) with member info; a repeat is
    // ClassWithId (1) naming the defining record's id (rule 5 for negative struct ids). Member values follow in order.
    private static void WriteClassId(Ctx c, string name, int lib, bool sys, int? forcedId, Mem[] ms)
    {
        BinaryWriter w = c.W;
        int id = forcedId ?? TakeId(c);
        if (c.Defined.TryGetValue(name, out int meta))
        {
            w.Write((byte)1); w.Write(id); w.Write(meta);
        }
        else
        {
            c.Defined[name] = id;
            w.Write((byte)(sys ? 4 : 5)); w.Write(id); Lps(w, name); w.Write(ms.Length);
            foreach (Mem m in ms) Lps(w, m.Name);
            foreach (Mem m in ms) w.Write(Bt(m.Kind));
            foreach (Mem m in ms)
            {
                switch (m.Kind)
                {
                    case K.Bool: w.Write((byte)1); break;
                    case K.U8: w.Write((byte)2); break;
                    case K.F64: w.Write((byte)6); break;
                    case K.I16: w.Write((byte)7); break;
                    case K.I32: w.Write((byte)8); break;
                    case K.I64: w.Write((byte)9); break;
                    case K.F32: w.Write((byte)11); break;
                    case K.Class: Lps(w, m.Cls!); w.Write(m.Lib); break;
                    case K.SysClass: Lps(w, m.Cls!); break;
                    case K.ByteArr: w.Write((byte)2); break;
                }
            }
            if (!sys) w.Write(lib);
        }
        foreach (Mem m in ms) m.Write(c);
    }

    private static Mem Co(string n, TurthemeColor v) => Sx(n, "System.Drawing.Color", 3, c =>
        WriteClass(c, "System.Drawing.Color", 3, false,
            St("name", v.Name), I64("value", v.Value), I16("knownColor", v.KnownColor), I16("state", v.State)));

    // List<string> (AcceptDataList, sec 2.3): System class, deferred; _version = _size (rule 7).
    private static Mem StrList(string n, IReadOnlyList<string>? v) => Sy(n, ListStrName, v is null ? null : c =>
        WriteClass(c, ListStrName, 0, true,
            new Mem("_items", K.StrArr, x => WStrArr(x, v, false)), I32("_size", v.Count), I32("_version", v.Count)));

    // Queue<string> (rule 11): _head 0, _tail = _size mod capacity, _version = _size.
    private static Mem Queue(string n, IReadOnlyList<string>? v) => Cl(n, QueueStrName, 5, v is null ? null : c =>
        WriteClass(c, QueueStrName, 5, false,
            new Mem("_array", K.StrArr, x => WStrArr(x, v, true)), I32("_head", 0),
            I32("_tail", v.Count % Capacity(v.Count, true)), I32("_size", v.Count), I32("_version", v.Count)));

    // Bitmap (deferred). Data is a MemberReference to ArraySinglePrimitive (15), itself deferred (sec 2.2).
    private static Mem Bmp(string n, byte[]? v) => Cl(n, "System.Drawing.Bitmap", 3, v is null ? null : c =>
        WriteClass(c, "System.Drawing.Bitmap", 3, false, new Mem("Data", K.ByteArr, x => Defer(x, y =>
        {
            int id = TakeId(y);
            y.W.Write((byte)15); y.W.Write(id); y.W.Write(v.Length); y.W.Write((byte)2); y.W.Write(v);
        }))));

    private static Mem Font(string n, TurthemeFontConfig? f, bool old) => Cl(n, "UsbMonitorL.FontConfig", 2, f is null ? null : c =>
    {
        var ms = new List<Mem>
        {
            Bo(P("isBold"), f.IsBold), St(P("name"), f.Name), I32(P("size"), f.Size), F32(P("interval"), f.Interval),
            Co(P("color"), f.Color),
        };
        if (!old) { ms.Add(Co(P("GrColor"), f.GrColor)); ms.Add(I32(P("GrDirection"), f.GrDirection)); }
        TurthemeTextAlignment? a = f.Alignment;
        ms.Add(Cl(P("alignment"), "UsbMonitorL.TextAlignment", 2, a is null ? null : x =>
            WriteClass(x, "UsbMonitorL.TextAlignment", 2, false, St(P("displayName"), a.DisplayName), I32(P("index"), a.Index))));
        WriteClass(c, "UsbMonitorL.FontConfig", 2, false, ms.ToArray());
    });

    private static Mem MDataM(string n, TurthemeMData? d) => Cl(n, "UsbMonitorL.M_Data", 2, d is null ? null : c =>
        WriteClass(c, "UsbMonitorL.M_Data", 2, false,
            St(P("content"), d.Content), Queue(P("DataQueue"), d.DataQueue), I32(P("queueLen"), d.QueueLen),
            Bo(P("ShowUnit"), d.ShowUnit), St(P("DataName"), d.DataName), St(P("Sanma_Eng_Name"), d.SanmaEngName),
            St(P("SubName"), d.SubName), St(P("b_DataName"), d.BDataName), St(P("DisplayName"), d.DisplayName),
            F64(P("Rate"), d.Rate), St(P("ValueWithUnit"), d.ValueWithUnit), St("_Value", d.Value), Bo("_IsEnabled", d.IsEnabled)));

    private static Mem Crop(string n, TurthemeTransFormInfo? t) => Cl(n, "UsbMonitorL.TransFormInfo", 2, t is null ? null : c =>
        WriteClass(c, "UsbMonitorL.TransFormInfo", 2, false, I32(P("ret"), t.Ret), I32(P("rotate"), t.Rotate),
            Sx(P("rect"), "System.Drawing.Rectangle", 3, x =>
                WriteClass(x, "System.Drawing.Rectangle", 3, false,
                    I32("x", t.Rect.X), I32("y", t.Rect.Y), I32("width", t.Rect.Width), I32("height", t.Rect.Height)))));

    private static Mem[] BaseMembers(TurthemeItem it, string px, bool old)
    {
        var ms = new List<Mem>
        {
            StrList(px + P("AcceptDataList"), it.AcceptDataList), Bo(px + P("hide"), it.Hide),
        };
        if (!old) ms.Add(Bo(px + P("useGradient"), it.UseGradient));
        ms.Add(Bo(px + P("enabled"), it.Enabled)); ms.Add(St(px + P("TypeName"), it.TypeName));
        ms.Add(St(px + P("SubTypeName"), it.SubTypeName)); ms.Add(St(px + "_DisplayName", it.DisplayName));
        ms.Add(I32(px + P("posX"), it.PosX)); ms.Add(I32(px + P("posY"), it.PosY));
        if (!old) { ms.Add(Bo(px + P("revert"), it.Revert)); ms.Add(Bo(px + P("fahrenheit"), it.Fahrenheit)); }
        ms.Add(MDataM(px + P("m_data"), it.MData)); ms.Add(Font(px + P("fontConfig"), it.FontConfig, old));
        return ms.ToArray();
    }

    private static void WItem(Ctx c, TurthemeItem it, int id)
    {
        bool v1 = c.Ver == "1.1.0.0", v4 = c.Ver == "4.1.1.2";
        var own = new List<Mem>();
        string cls;
        switch (it)
        {
            case TurthemeGraphItem:
                WriteClassId(c, "UsbMonitorL.GraphItem", 2, false, id, BaseMembers(it, "", v1));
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
                own.Add(Bo(P("useBlock"), a.UseBlock));
                if (!v1) own.Add(Bo(P("revert"), a.OwnRevert));
                if (!v1) own.Add(Bo(P("round"), a.Round));
                own.Add(Bo(P("trBack"), a.TrBack));
                if (v1) own.Add(Bo(P("useGradient"), a.UseGradient));
                own.Add(Bo(P("fillBack"), a.FillBack)); own.Add(I32(P("archWidth"), a.ArchWidth));
                own.Add(I32(P("lineWidth"), a.LineWidth)); own.Add(I32(P("diameter"), a.Diameter));
                own.Add(I32(P("height"), a.Height)); own.Add(I32(P("startPer"), a.StartPer));
                if (!v1) own.Add(I32(P("totalAngel"), a.TotalAngel));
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
            case TurthemeClock k:
                cls = "UsbMonitorL.GraphClock";
                own.Add(I32(P("centerX"), k.CenterX)); own.Add(I32(P("centerY"), k.CenterY));
                own.Add(I32(P("o_Y"), k.OY)); own.Add(I32(P("o_X"), k.OX));
                own.Add(I32(P("angle"), k.Angle)); own.Add(I32(P("endAngle"), k.EndAngle));
                own.Add(Bo(P("moveOpoint"), k.MoveOpoint));
                own.Add(F64("GraphImage+step", k.Step)); own.Add(F64("GraphImage+" + P("zoom_rate"), k.ZoomRate));
                own.Add(Bmp("GraphImage+" + P("bitmap"), k.Bitmap)); own.Add(Bmp("GraphImage+" + P("O_bitmap"), k.OBitmap));
                own.Add(St("GraphImage+" + P("ImgName"), k.ImgName));
                break;
            case TurthemeImage im:
                cls = "UsbMonitorL.GraphImage";
                own.Add(F64("step", im.Step)); own.Add(F64(P("zoom_rate"), im.ZoomRate));
                own.Add(Bmp(P("bitmap"), im.Bitmap)); own.Add(Bmp(P("O_bitmap"), im.OBitmap));
                own.Add(St(P("ImgName"), im.ImgName));
                break;
            default: throw new ArgumentException(it.GetType().Name);
        }
        own.AddRange(BaseMembers(it, "GraphItem+", v1));
        WriteClassId(c, cls, 2, false, id, own.ToArray());
    }

    // Item array (BinaryArray 7, rule 8): length = capacity; slots past the count are null runs.
    private static void WItemArray(Ctx c, IReadOnlyList<TurthemeItem> items)
    {
        int arrId = TakeId(c);
        int cap = Capacity(items.Count, false);
        var ids = new int[items.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = c.Alloc();
        BinaryWriter w = c.W;
        w.Write((byte)7); w.Write(arrId); w.Write((byte)0); w.Write(1); w.Write(cap);
        w.Write((byte)4); Lps(w, "UsbMonitorL.GraphItem"); w.Write(2);
        foreach (int eid in ids) { w.Write((byte)9); w.Write(eid); }
        WNulls(w, cap - items.Count);
        for (int i = 0; i < ids.Length; i++)
        {
            TurthemeItem it = items[i]; int id = ids[i];
            c.Pending.Enqueue(x => WItem(x, it, id));
        }
    }

    internal static byte[] BuildThemeFile(string ver, string name, int width, int height, bool landscape, int frameRate,
        IReadOnlyList<TurthemeItem> items)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, new UTF8Encoding(false));
        var c = new Ctx { W = w, Ver = ver };
        w.Write((byte)0); w.Write(1); w.Write(-1); w.Write(1); w.Write(0);
        Library(w, 2, "UsbMonitorL, Version=" + ver + ", Culture=neutral, PublicKeyToken=null");
        Library(w, 3, LibDraw); Library(w, 4, LibBase); Library(w, 5, LibSys);

        var tm = new List<Mem>();
        if (ver == "3.1.1.0") tm.Add(Bo(P("IsChanged"), false));
        tm.Add(Bo(P("setColor"), false)); tm.Add(Co(P("frontColor"), default)); tm.Add(Co(P("backColor"), default));
        tm.Add(Bo(P("isVisualTheme"), false)); tm.Add(Bo(P("isTempTheme"), false)); tm.Add(Bo(P("isAidaTheme"), false));
        tm.Add(Bo(P("isAidaTransparent"), false)); tm.Add(St(P("aidaLoadMark"), null)); tm.Add(Bo(P("reload"), false));
        tm.Add(St(P("name"), name)); tm.Add(Bo(P("isLanscape"), landscape)); tm.Add(I32(P("width"), width));
        tm.Add(I32(P("height"), height)); tm.Add(St(P("themePath"), null)); tm.Add(Bmp(P("themePic"), null));
        tm.Add(St(P("videoPath"), null)); tm.Add(St(P("o_videoPath"), null)); tm.Add(St(P("videoTargetPath"), null));
        tm.Add(St(P("videoName"), null));
        if (ver != "1.1.0.0") tm.Add(I32(P("FrameRate"), frameRate));
        tm.Add(Cl(P("GraphList"), ObsNameV(ver), 4, x => WriteClass(x, ObsNameV(ver), 4, false,
            Cl("_monitor", MonitorNameV(ver), 4, y => WriteClass(y, MonitorNameV(ver), 4, false, I32("_busyCount", 0))),
            Sy("Collection`1+items", ListNameV(ver), y => WriteClass(y, ListNameV(ver), 0, true,
                Cl("_items", "UsbMonitorL.GraphItem[]", 2, z => WItemArray(z, items)),
                I32("_size", items.Count), I32("_version", items.Count))))));
        WriteClassId(c, "UsbMonitorL.Theme", 2, false, 1, tm.ToArray());
        while (c.Pending.Count > 0) c.Pending.Dequeue()(c);
        w.Write((byte)11);
        w.Flush();
        return ms.ToArray();
    }

    private static TurthemeColor Col(uint argb, string? name = null) => new(name, argb, 0, 2);

    private static TurthemeFontConfig FullFont(string name) => new()
    {
        IsBold = true, Name = name, Size = 14, Interval = 1.5f, Color = Col(0xFF336699, "FontC"),
        GrColor = Col(0x80AABBCC), GrDirection = 3,
        Alignment = new TurthemeTextAlignment { DisplayName = "Middle", Index = 1 },
    };

    private static TurthemeMData FullMData(string dn) => new()
    {
        Content = "c-" + dn, DataQueue = new[] { "q1", "q2", "q3" }, QueueLen = 10, ShowUnit = true, DataName = dn,
        SanmaEngName = "sanma", SubName = "sub", BDataName = "bdn", DisplayName = "disp-" + dn, Rate = 0.52,
        ValueWithUnit = "42 C", Value = "42", IsEnabled = true,
    };

    private static TurthemeItem[] FullItems() => new TurthemeItem[]
    {
        new TurthemeGraphItem
        {
            AcceptDataList = new[] { "a", "b" }, Hide = true, UseGradient = true, Enabled = true, TypeName = "Data",
            SubTypeName = null, DisplayName = "Item Data", PosX = 11, PosY = 22, Revert = true, Fahrenheit = true,
            MData = FullMData("cpu"), FontConfig = FullFont("Arial"),
        },
        new TurthemeGraphItem
        {
            AcceptDataList = new[] { "t" }, Hide = false, UseGradient = false, Enabled = true, TypeName = "Text",
            DisplayName = "Item Text", PosX = 33, PosY = 44, Revert = false, Fahrenheit = true,
            MData = FullMData("txt"), FontConfig = FullFont("Segoe UI"),
        },
        new TurthemeStatuBar
        {
            AcceptDataList = new[] { "s" }, Hide = false, UseGradient = true, Enabled = true, TypeName = "StatuBar",
            DisplayName = "Item Statu", PosX = 5, PosY = 6, Revert = true, Fahrenheit = false,
            MData = FullMData("sb"), FontConfig = FullFont("Tahoma"),
            Direction = 3, TrBack = true, OwnUseGradient = true, FillBack = true, LineWidth = 2, Width = 100, Height = 20,
            Radius = 4, FrontColor = Col(0xFF112233), FrontAlpha = 200, BackColor = Col(0x7F445566), BackAlpha = 100,
            GradientColor = Col(0xFFAABBCC), UseSubsection = true, SplitBlockWidth = 7, SplitBlankWidth = 3,
        },
        new TurthemeArchBar
        {
            AcceptDataList = new[] { "ab" }, Hide = true, UseGradient = true, Enabled = true, TypeName = "ArchBar",
            DisplayName = "Item Arch", PosX = 7, PosY = 8, Revert = true, Fahrenheit = true,
            MData = FullMData("ab"), FontConfig = FullFont("Verdana"),
            UseBlock = true, OwnRevert = true, Round = true, TrBack = true, FillBack = true,
            ArchWidth = 12, LineWidth = 3, Diameter = 90, Height = 91, StartPer = 50, TotalAngel = 270,
            FrontColor = Col(0xFF010203), FrontAlpha = 210, BackColor = Col(0xFF040506), BackAlpha = 110,
            SplitBlockWidth = 9, SplitBlankWidth = 4, HasRingBorder = true, GradientColor = Col(0xFF0A0B0C),
        },
        new TurthemeLine
        {
            AcceptDataList = new[] { "l" }, Hide = false, UseGradient = true, Enabled = true, TypeName = "Chart",
            DisplayName = "Item Line", PosX = 9, PosY = 10, Revert = true, Fahrenheit = false,
            MData = FullMData("ln"), FontConfig = FullFont("Courier"),
            LineColor = Col(0xFFFF0000), FillColor = Col(0x4000FF00), BorderColor = Col(0xFF0000FF), LineWidth = 2,
            RollDirection = true, Width = 300, MaxValue = 99.5f, Height = 80, BorderWidth = 1, ColumnWidth = 5,
            Coefficient = 1.25f,
        },
        new TurthemeAnimation
        {
            AcceptDataList = new[] { "an" }, Hide = false, UseGradient = false, Enabled = true, TypeName = "Animation",
            DisplayName = "Item Anim", PosX = 12, PosY = 13, Revert = true, Fahrenheit = true,
            MData = FullMData("an"), FontConfig = FullFont("Impact"),
            Step = 0.25, ZoomRate = 1.75, MidLevel = 3, Bitmap = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 255 },
            OBitmap = null, SBitmap = new byte[] { 9, 8, 7 }, VideoName = "clip.mp4",
            Crop = new TurthemeTransFormInfo { Ret = 1, Rotate = 90, Rect = new TurthemeRect(1, 2, 3, 4) },
            Direction = 0, FilePath = "C:\\v\\clip.mp4", PotritMode = true, Ration = 1, SWidth = 960, SHeight = 320,
        },
    };

    /// <summary>Expected model after reading a file of the given version (absent members take defaults, sec 5).</summary>
    private static TurthemeItem Strip(TurthemeItem it, string ver)
    {
        bool v1 = ver == "1.1.0.0", v4 = ver == "4.1.1.2";
        TurthemeItem r = it;
        if (v1)
            r = r with { UseGradient = false, Revert = false, Fahrenheit = false };
        if (v1 && r.FontConfig is { } f)
            r = r with { FontConfig = f with { GrColor = default, GrDirection = 0 } };
        switch (r)
        {
            case TurthemeStatuBar s when !v4:
                return s with { FrontAlpha = 0, BackAlpha = 0, SplitBlockWidth = 0, SplitBlankWidth = 0 };
            case TurthemeArchBar a when v1:
                return a with
                {
                    UseGradient = it.UseGradient, OwnRevert = false, Round = false, TotalAngel = 0, FrontAlpha = 0, BackAlpha = 0,
                    SplitBlockWidth = 0, SplitBlankWidth = 0, HasRingBorder = false,
                };
            case TurthemeArchBar a:
                a = a with { UseGradient = false };
                return v4 ? a : a with { FrontAlpha = 0, BackAlpha = 0, SplitBlockWidth = 0, SplitBlankWidth = 0, HasRingBorder = false };
            default: return r;
        }
    }

    private static void DeepEqual(object? exp, object? act, string path)
    {
        if (exp is null || act is null)
        {
            Assert.True(exp is null && act is null, path + ": null mismatch (expected " + (exp ?? "null") + ", actual " + (act ?? "null") + ")");
            return;
        }
        Type t = exp.GetType();
        Assert.True(t == act.GetType(), path + ": type " + t.Name + " vs " + act.GetType().Name);
        if (exp is string || t.IsValueType) { Assert.True(exp.Equals(act), path + ": " + exp + " != " + act); return; }
        if (exp is byte[] eb) { Assert.Equal(eb, (byte[])act); return; }
        if (exp is IEnumerable<string> es) { Assert.Equal(es, (IEnumerable<string>)act); return; }
        foreach (var p in t.GetProperties())
            if (p.GetIndexParameters().Length == 0 && p.Name != "SourceVersion")   // provenance metadata, not content (CEO ruling)
                DeepEqual(p.GetValue(exp), p.GetValue(act), path + "." + p.Name);
    }

    [Fact]
    public void T02_Read_one_item_per_class()
    {
        TurthemeItem[] expected = FullItems().Select(i => Strip(i, "4.1.1.2")).ToArray();
        TurthemeTheme theme = ReadBytes(BuildThemeFile("4.1.1.2", "Items Theme", 960, 320, false, 30, expected));

        Assert.Equal("Items Theme", theme.Name);
        Assert.Equal(30, theme.FrameRate);
        Assert.Equal(6, theme.Items.Count);
        Assert.IsType<TurthemeGraphItem>(theme.Items[0]);
        Assert.Equal("Data", theme.Items[0].TypeName);
        Assert.IsType<TurthemeGraphItem>(theme.Items[1]);
        Assert.Equal("Text", theme.Items[1].TypeName);
        Assert.IsType<TurthemeStatuBar>(theme.Items[2]);
        Assert.IsType<TurthemeArchBar>(theme.Items[3]);
        Assert.IsType<TurthemeLine>(theme.Items[4]);
        Assert.IsType<TurthemeAnimation>(theme.Items[5]);

        var arch = (TurthemeArchBar)theme.Items[3];
        long argb = arch.FrontColor.Value;
        Assert.Equal(0xFF, (int)((argb >> 24) & 0xFF));
        Assert.Equal(0x01, (int)((argb >> 16) & 0xFF));
        Assert.Equal(0x02, (int)((argb >> 8) & 0xFF));
        Assert.Equal(0x03, (int)(argb & 0xFF));
        Assert.Equal(0x4000FF00L, ((TurthemeLine)theme.Items[4]).FillColor.Value);

        for (int i = 0; i < expected.Length; i++)
            DeepEqual(expected[i], theme.Items[i], "Items[" + i + "]");
    }

    [Theory]
    [InlineData("3.1.1.0")]
    [InlineData("4.1.1.2")]
    public void T16_Source_version_is_reported(string ver)
    {
        // SourceVersion is provenance set by the reader from the file header; it must equal the fixture version.
        TurthemeItem[] expected = ItemsForVersion(ver).Select(i => Strip(i, ver)).ToArray();
        TurthemeTheme theme = ReadBytes(BuildThemeFile(ver, "Src " + ver, 960, 320, false, 30, expected));

        Assert.Equal(ver, theme.SourceVersion);
        Assert.Equal(expected.Length, theme.Items.Count);
    }

    private static TurthemeItem[] ItemsForVersion(string ver)
    {
        TurthemeItem[] f = FullItems();
        TurthemeItem Pick(Type t) => f.First(i => i.GetType() == t);
        return ver switch
        {
            "1.1.0.0" => new[] { f[0], f[1], Pick(typeof(TurthemeArchBar)) },
            "1.1.1.0" => new[] { f[0], f[1], Pick(typeof(TurthemeAnimation)) },
            _ => f,
        };
    }

    [Theory]
    [InlineData("1.1.0.0")]
    [InlineData("1.1.1.0")]
    [InlineData("3.1.1.0")]
    [InlineData("4.1.1.2")]
    public void T06_Per_version_read_defaults(string ver)
    {
        // The fixture writes only the members that exist in this version; the expectation is the source with absent members at default.
        TurthemeItem[] expected = ItemsForVersion(ver).Select(i => Strip(i, ver)).ToArray();
        TurthemeTheme theme = ReadBytes(BuildThemeFile(ver, "Ver " + ver, 1920, 480, true, 25, expected));

        Assert.Equal("Ver " + ver, theme.Name);
        Assert.Equal(1920, theme.Width);
        Assert.Equal(480, theme.Height);
        Assert.True(theme.IsLandscape);
        Assert.Equal(ver == "1.1.0.0" ? 0 : 25, theme.FrameRate);
        Assert.Equal(expected.Length, theme.Items.Count);

        for (int i = 0; i < expected.Length; i++)
            DeepEqual(expected[i], theme.Items[i], ver + " Items[" + i + "]");

        if (ver == "1.1.0.0")
        {
            Assert.False(theme.Items[0].Revert);
            Assert.False(theme.Items[0].UseGradient);
            Assert.Equal(default, theme.Items[0].FontConfig!.GrColor);
            Assert.Equal(0, theme.Items[0].FontConfig!.GrDirection);
        }
        if (ver is "1.1.0.0" or "3.1.1.0")
        {
            var arch = theme.Items.OfType<TurthemeArchBar>().Single();
            Assert.Equal((byte)0, arch.FrontAlpha);
            Assert.Equal(0, arch.SplitBlockWidth);
            Assert.False(arch.HasRingBorder);
        }
    }

    private static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52 };

    [Fact]
    public void T02b_Read_Image_and_Clock_items()
    {
        TurthemeItem image = Strip(new TurthemeImage
        {
            AcceptDataList = new[] { "img" }, Hide = false, UseGradient = true, Enabled = true, TypeName = "Image",
            DisplayName = "Item Image", PosX = 14, PosY = 15, Revert = true, Fahrenheit = true,
            MData = FullMData("img"), FontConfig = FullFont("Arial"),
            Step = 0.5, ZoomRate = 2.25, Bitmap = PngBytes, OBitmap = new byte[] { 1, 2, 3 }, ImgName = "bg.png",
        }, "3.1.1.0");
        TurthemeTheme t3 = ReadBytes(BuildThemeFile("3.1.1.0", "Image Theme", 960, 320, false, 30, new[] { image }));
        Assert.Single(t3.Items);
        Assert.IsType<TurthemeImage>(t3.Items[0]);
        Assert.Equal("Image", t3.Items[0].TypeName);
        var img = (TurthemeImage)t3.Items[0];
        Assert.Equal(PngBytes, img.Bitmap);
        Assert.Equal("bg.png", img.ImgName);
        DeepEqual(image, t3.Items[0], "Image");

        TurthemeItem clock = Strip(new TurthemeClock
        {
            AcceptDataList = new[] { "clk" }, Hide = true, Enabled = true, TypeName = "Clock",
            DisplayName = "Item Clock", PosX = 16, PosY = 17, MData = FullMData("clk"), FontConfig = FullFont("Tahoma"),
            Step = 1.5, ZoomRate = 0.75, Bitmap = PngBytes, OBitmap = null, ImgName = "hand.png",
            CenterX = 160, CenterY = 120, OY = 7, OX = 8, Angle = 45, EndAngle = 270, MoveOpoint = true,
        }, "1.1.0.0");
        TurthemeTheme t1 = ReadBytes(BuildThemeFile("1.1.0.0", "Clock Theme", 960, 320, false, 0, new[] { clock }));
        Assert.Single(t1.Items);
        Assert.IsType<TurthemeClock>(t1.Items[0]);
        Assert.Equal("Clock", t1.Items[0].TypeName);
        var clk = (TurthemeClock)t1.Items[0];
        Assert.Equal(160, clk.CenterX);
        Assert.Equal(270, clk.EndAngle);
        Assert.True(clk.MoveOpoint);
        DeepEqual(clock, t1.Items[0], "Clock");
    }

    [Fact]
    public void U1_Read_v1_ArchBar_own_useGradient_folds_into_UseGradient()
    {
        // Spec S04 sec 5 rule U1: 1.1.0.0 GraphArchBar has own useGradient=true, base useGradient=false.
        // In a v1 file the base member is absent and the model UseGradient is the own value, so "own=true" is expressed as UseGradient=true.
        TurthemeItem arch = Strip(FullItems()[3] with { UseGradient = true }, "1.1.0.0");
        TurthemeTheme t = ReadBytes(BuildThemeFile("1.1.0.0", "U1 Gradient", 960, 320, false, 0, new[] { arch }));
        Assert.Single(t.Items);
        var a = Assert.IsType<TurthemeArchBar>(t.Items[0]);
        Assert.True(a.UseGradient, "U1: own useGradient=true with base false must fold into UseGradient=true");
    }

    // ---- T17/T18: VIS reader (S04 sec 8). Model level: hide/enabled read back exactly as written. ----

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void T17_VIS_reader_returns_written_hide_and_enabled_for_every_item_class(bool hide, bool enabled)
    {
        TurthemeItem[] items = ItemsForVersion("4.1.1.2").Select(i => i with { Hide = hide, Enabled = enabled }).ToArray();
        TurthemeTheme theme = ReadBytes(BuildThemeFile("4.1.1.2", "VIS T17", 960, 320, false, 24, items));

        Assert.Equal(items.Length, theme.Items.Count);
        var classes = new HashSet<Type>();
        for (int i = 0; i < items.Length; i++)
        {
            Assert.Equal(hide, theme.Items[i].Hide);
            Assert.Equal(enabled, theme.Items[i].Enabled);
            classes.Add(theme.Items[i].GetType());
        }
        Assert.True(classes.Count >= 5, "fixture must cover several item classes, got " + classes.Count);
    }

    [CorpusFact]
    public void T18_Corpus_every_file_has_a_visible_item_and_counts_are_reported()
    {
        string dir = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS")!;
        string[] files = Directory.GetFiles(dir, "*.turtheme", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        var noVisible = new List<string>();
        int items = 0;
        int hidden = 0;
        int enabledCount = 0;
        foreach (string f in files)
        {
            TurthemeTheme t = ReadBytes(File.ReadAllBytes(f));
            items += t.Items.Count;
            hidden += t.Items.Count(i => i.Hide);
            enabledCount += t.Items.Count(i => i.Enabled);
            if (!t.Items.Any(i => !i.Hide)) noVisible.Add(Path.GetFileName(f));
        }
        Assert.True(items > 0, "corpus has no items");
        Console.WriteLine($"T18 files={files.Length} items={items} hide=true={hidden} enabled=true={enabledCount}");
        Assert.True(noVisible.Count == 0, "files with no hide==false item: " + string.Join(", ", noVisible.Take(10)));
    }

    [CorpusFact]
    public void T15_Corpus_read()
    {
        string? dir = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS");
        string[] files = Directory.GetFiles(dir!, "*.turtheme", SearchOption.AllDirectories);
        var failures = new List<string>();
        int items = 0;
        foreach (string f in files)
        {
            try { items += ReadBytes(File.ReadAllBytes(f)).Items.Count; }
            catch (Exception e) { failures.Add(Path.GetFileName(f) + ": " + e.GetType().Name + ": " + e.Message); }
        }
        Assert.True(failures.Count == 0,
            "corpus files=" + files.Length + " items=" + items + " failed=" + failures.Count + " | " + string.Join(" | ", failures.Take(10)));
        Assert.True(items >= 0);
    }
}

/// <summary>Fact skipped (reported as skipped) unless env TURZX_THEME_CORPUS names an existing directory (xunit 2.9 has no dynamic skip).</summary>
public sealed class CorpusFactAttribute : FactAttribute
{
    public CorpusFactAttribute()
    {
        string? d = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS");
        if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) Skip = "TURZX_THEME_CORPUS not set";
    }
}
