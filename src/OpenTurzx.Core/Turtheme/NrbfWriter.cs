// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;

namespace OpenTurzx.Core.Turtheme;

/// <summary>Minimal MS-NRBF record emitter for the record kinds of spec S04 sec 2 (internal helper of TurthemeWriter).</summary>
internal sealed class NrbfWriter
{
    internal enum K { Bool, U8, I16, I32, I64, F32, F64, Str, Class, SysClass, StrArr, ByteArr }

    /// <summary>One class member: wire name, kind, optional type info, and the value emitter.</summary>
    internal sealed record Mem(string Name, K Kind, Action<NrbfWriter> Write, string? Cls = null, int Lib = 0);

    // Ids (writer rule 4): root 1; libraries 2-5 up front; every other id comes from one counter.
    private readonly BinaryWriter _w;
    private readonly Queue<Action<NrbfWriter>> _pending = new();
    private readonly Dictionary<string, int> _defined = new(StringComparer.Ordinal);  // class name -> defining id (negative for structs)
    private readonly Dictionary<string, int> _strings = new(StringComparer.Ordinal);  // string value -> id of its record 6
    private int _next = 6;
    private int? _forcedId;

    public NrbfWriter(Stream s) => _w = new BinaryWriter(s, new UTF8Encoding(false), leaveOpen: true);

    public void Header()
    {
        _w.Write((byte)0); _w.Write(1); _w.Write(-1); _w.Write(1); _w.Write(0);
    }

    public void Library(int id, string name)
    {
        _w.Write((byte)12); _w.Write(id); Lps(name);
    }

    /// <summary>Writes queued (deferred) records FIFO, then MessageEnd.</summary>
    public void Finish()
    {
        while (_pending.Count > 0) _pending.Dequeue()(this);
        _w.Write((byte)11);
        _w.Flush();
    }

    private int TakeId()
    {
        int id = _forcedId ?? _next++;
        _forcedId = null;
        return id;
    }

    /// <summary>MemberReference (9) now; the record body is written after the current record completes (FIFO).</summary>
    public void Defer(Action<NrbfWriter> body)
    {
        int id = _next++;
        _w.Write((byte)9); _w.Write(id);
        _pending.Enqueue(x => { x._forcedId = id; body(x); });
    }

    private void Lps(string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        int len = b.Length;
        while (len >= 0x80) { _w.Write((byte)(len | 0x80)); len >>= 7; }
        _w.Write((byte)len);
        _w.Write(b);
    }

    // Null runs: one null is 10; two or more are 13 with a byte count (max 255 per record).
    private void Nulls(int n)
    {
        while (n > 0)
        {
            int k = Math.Min(n, 255);
            if (k == 1) _w.Write((byte)10);
            else { _w.Write((byte)13); _w.Write((byte)k); }
            n -= k;
        }
    }

    /// <summary>Rule 8: 0 for an empty List, else 4, 8, 16, ... >= count; Queue never below 4.</summary>
    public static int Capacity(int count, bool queue)
    {
        if (count == 0 && !queue) return 0;
        int cap = 4;
        while (cap < count) cap *= 2;
        return cap;
    }

    /// <summary>Strings (rules 1, 2): first use inline record 6; an equal later value is a 9; null is 10.</summary>
    public void Str(string? v)
    {
        if (v is null) { _w.Write((byte)10); return; }
        if (_strings.TryGetValue(v, out int known)) { _w.Write((byte)9); _w.Write(known); return; }
        int id = _next++;
        _strings[v] = id;
        _w.Write((byte)6); _w.Write(id); Lps(v);
    }

    /// <summary>String array member: 9 now, ArraySingleString (17) deferred; unused slots are null runs.</summary>
    public void StrArr(IReadOnlyList<string> v, bool queue) => Defer(x =>
    {
        int id = x.TakeId();
        int cap = Capacity(v.Count, queue);
        x._w.Write((byte)17); x._w.Write(id); x._w.Write(cap);
        foreach (string s in v) x.Str(s);
        x.Nulls(cap - v.Count);
    });

    /// <summary>Bitmap Data: 9 now, ArraySinglePrimitive (15) deferred.</summary>
    public void ByteArr(byte[] v) => Defer(y =>
    {
        int id = y.TakeId();
        y._w.Write((byte)15); y._w.Write(id); y._w.Write(v.Length); y._w.Write((byte)2); y._w.Write(v);
    });

    /// <summary>Item array (BinaryArray 7, rule 8): length = capacity; element records are queued after the array.</summary>
    public void ObjectArray(string elemClass, int lib, int capacity, IReadOnlyList<Action<NrbfWriter, int>> itemWriters)
    {
        int arrId = TakeId();
        var ids = new int[itemWriters.Count];
        for (int i = 0; i < ids.Length; i++) ids[i] = _next++;
        BinaryWriter w = _w;
        w.Write((byte)7); w.Write(arrId); w.Write((byte)0); w.Write(1); w.Write(capacity);
        w.Write((byte)4); Lps(elemClass); w.Write(lib);
        foreach (int id in ids) { w.Write((byte)9); w.Write(id); }
        Nulls(capacity - ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            int id = ids[i]; Action<NrbfWriter, int> wr = itemWriters[i];
            _pending.Enqueue(x => wr(x, id));
        }
    }

    /// <summary>Class record: first instance is 5 (4 for System classes); a repeat is ClassWithId (1).</summary>
    public void Class(string name, int lib, bool sys, int? forcedId, params Mem[] ms)
    {
        BinaryWriter w = _w;
        int id = forcedId ?? TakeId();
        if (_defined.TryGetValue(name, out int meta))
        {
            w.Write((byte)1); w.Write(id); w.Write(meta);
        }
        else
        {
            _defined[name] = id;
            w.Write((byte)(sys ? 4 : 5)); w.Write(id); Lps(name); w.Write(ms.Length);
            foreach (Mem m in ms) Lps(m.Name);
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
                    case K.Class: Lps(m.Cls!); w.Write(m.Lib); break;
                    case K.SysClass: Lps(m.Cls!); break;
                    case K.ByteArr: w.Write((byte)2); break;
                }
            }
            if (!sys) w.Write(lib);
        }
        foreach (Mem m in ms) m.Write(this);
    }

    // Non-struct object member (rules 1, 3): null is ObjectNull (10); otherwise a deferred record.
    private static void Obj(NrbfWriter c, Action<NrbfWriter>? body)
    {
        if (body is null) c._w.Write((byte)10); else c.Defer(body);
    }

    private static byte Bt(K k) => k switch
    {
        K.Str => 1, K.SysClass => 3, K.Class => 4, K.StrArr => 6, K.ByteArr => 7, _ => 0,
    };

    // Member factories.
    public static Mem Bo(string n, bool v) => new(n, K.Bool, c => c._w.Write(v));
    public static Mem U8(string n, byte v) => new(n, K.U8, c => c._w.Write(v));
    public static Mem I16(string n, short v) => new(n, K.I16, c => c._w.Write(v));
    public static Mem I32(string n, int v) => new(n, K.I32, c => c._w.Write(v));
    public static Mem I64(string n, long v) => new(n, K.I64, c => c._w.Write(v));
    public static Mem F32(string n, float v) => new(n, K.F32, c => c._w.Write(v));
    public static Mem F64(string n, double v) => new(n, K.F64, c => c._w.Write(v));
    public static Mem St(string n, string? v) => new(n, K.Str, c => c.Str(v));
    public static Mem Cl(string n, string cls, int lib, Action<NrbfWriter>? w) =>
        new(n, K.Class, c => Obj(c, w), cls, lib);
    public static Mem Sy(string n, string cls, Action<NrbfWriter>? w) =>
        new(n, K.SysClass, c => Obj(c, w), cls);
    /// <summary>Struct (Color, Rectangle): written inline with a negative id (rule 5).</summary>
    public static Mem Sx(string n, string cls, int lib, Action<NrbfWriter> body) =>
        new(n, K.Class, c => { c._forcedId = -c._next++; body(c); }, cls, lib);
    public static Mem SA(string n, IReadOnlyList<string> v, bool queue) => new(n, K.StrArr, c => c.StrArr(v, queue));
    public static Mem BA(string n, byte[] v) => new(n, K.ByteArr, c => c.ByteArr(v));
}
