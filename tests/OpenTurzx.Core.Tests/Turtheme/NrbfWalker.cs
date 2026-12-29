// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;

namespace OpenTurzx.Core.Tests.Turtheme;

/// <summary>One NRBF record as read from the wire. Shape only; no semantic decoding.</summary>
internal sealed class NrbfNode
{
    public byte Code;
    public int Id;
    public int LibId;
    public string? ClassName;
    public int MetaId;
    public string[] MemberNames = Array.Empty<string>();
    public byte[] MemberTypes = Array.Empty<byte>();
    public byte[] PrimTypes = Array.Empty<byte>();
    public List<(string Name, object? Value)> Members = new();
    public List<object?> Elements = new();
    public List<int> NullRuns = new();   // one entry per null record in an array: 10 -> 1, 13 -> count
    public string? Text;
    public byte[]? Bytes;
    public int Length;
}

internal sealed record NrbfRef(int Id);
internal sealed record NrbfNullRun(int Count);

internal sealed class NrbfDoc
{
    public readonly HashSet<byte> Codes = new();
    public readonly List<byte> TopLevel = new();
    public readonly List<string> ClassDefs = new();          // names of records 5 and 4
    public readonly Dictionary<int, NrbfNode> ById = new();
    public readonly Dictionary<int, string> Libraries = new();
    public readonly List<NrbfNode> All = new();
    public readonly List<string> Problems = new();           // encoding rule violations
    public NrbfNode? Root;

    public object? Resolve(object? v) => v is NrbfRef r && ById.TryGetValue(r.Id, out NrbfNode? n) ? n : v;
}

/// <summary>Raw NRBF record walker for writer tests (S04 sec 2, 7 T04). Reads record shape only.</summary>
internal static class NrbfWalker
{
    public static NrbfDoc Walk(byte[] data)
    {
        var d = new NrbfDoc();
        using var br = new BinaryReader(new MemoryStream(data), Encoding.UTF8, false);
        byte first = br.ReadByte();
        d.Codes.Add(first);
        d.TopLevel.Add(first);
        if (first != 0) d.Problems.Add("first record is not SerializedStreamHeader");
        int rootId = br.ReadInt32();
        br.ReadInt32(); br.ReadInt32(); br.ReadInt32();
        while (true)
        {
            byte code = br.ReadByte();
            d.TopLevel.Add(code);
            if (code == 11) { d.Codes.Add(code); break; }
            if (code == 12)
            {
                d.Codes.Add(code);
                int lid = br.ReadInt32();
                if (d.ById.ContainsKey(lid) || d.Libraries.ContainsKey(lid)) d.Problems.Add("duplicate id " + lid);
                d.Libraries[lid] = br.ReadString();
                continue;
            }
            Record(d, br, code);
        }
        d.Root = d.ById.TryGetValue(rootId, out NrbfNode? root) ? root : null;
        return d;
    }

    private static object? Record(NrbfDoc d, BinaryReader br, byte code)
    {
        d.Codes.Add(code);
        switch (code)
        {
            case 6:
            {
                NrbfNode n = Declare(d, new NrbfNode { Code = 6, Id = br.ReadInt32() });
                n.Text = br.ReadString();
                return n;
            }
            case 9: return new NrbfRef(br.ReadInt32());
            case 10: return null;
            case 13: return new NrbfNullRun(br.ReadByte());
            case 1: case 4: case 5: return ClassRecord(d, br, code);
            case 7: return ArrayRecord(d, br);
            case 15:
            {
                NrbfNode n = Declare(d, new NrbfNode { Code = 15, Id = br.ReadInt32() });
                n.Length = br.ReadInt32();
                byte pt = br.ReadByte();
                if (pt != 2) d.Problems.Add("primitive array type " + pt);
                n.Bytes = br.ReadBytes(n.Length);
                return n;
            }
            case 17:
            {
                NrbfNode n = Declare(d, new NrbfNode { Code = 17, Id = br.ReadInt32() });
                n.Length = br.ReadInt32();
                Elements(d, br, n);
                return n;
            }
            default:
                throw new InvalidDataException("unsupported record code " + code);
        }
    }

    private static NrbfNode ClassRecord(NrbfDoc d, BinaryReader br, byte code)
    {
        if (code == 1)
        {
            int oid = br.ReadInt32();
            int meta = br.ReadInt32();
            if (!d.ById.TryGetValue(meta, out NrbfNode? def) || def.ClassName is null || def.Code == 1)
                throw new InvalidDataException("ClassWithId metadata id " + meta + " has no class definition");
            NrbfNode r = Declare(d, new NrbfNode
            {
                Code = 1, Id = oid, MetaId = meta, ClassName = def.ClassName,
                MemberNames = def.MemberNames, MemberTypes = def.MemberTypes, PrimTypes = def.PrimTypes,
            });
            Members(d, br, r);
            return r;
        }
        int id = br.ReadInt32();
        string name = br.ReadString();
        int count = br.ReadInt32();
        var names = new string[count];
        for (int i = 0; i < count; i++) names[i] = br.ReadString();
        byte[] types = br.ReadBytes(count);
        var prims = new byte[count];
        for (int i = 0; i < count; i++)
        {
            switch (types[i])
            {
                case 0: case 7: prims[i] = br.ReadByte(); break;
                case 3: br.ReadString(); break;
                case 4: br.ReadString(); br.ReadInt32(); break;
            }
        }
        int lib = code == 5 ? br.ReadInt32() : 0;
        d.ClassDefs.Add(name);
        NrbfNode n = Declare(d, new NrbfNode
        {
            Code = code, Id = id, LibId = lib, ClassName = name,
            MemberNames = names, MemberTypes = types, PrimTypes = prims,
        });
        Members(d, br, n);
        return n;
    }

    private static void Members(NrbfDoc d, BinaryReader br, NrbfNode n)
    {
        for (int i = 0; i < n.MemberNames.Length; i++)
        {
            object? v = n.MemberTypes[i] == 0 ? Primitive(br, n.PrimTypes[i]) : Record(d, br, br.ReadByte());
            n.Members.Add((n.MemberNames[i], v));
        }
    }

    private static object Primitive(BinaryReader br, byte pt)
    {
        switch (pt)
        {
            case 1: return br.ReadBoolean();
            case 2: return br.ReadByte();
            case 6: return br.ReadDouble();
            case 7: return br.ReadInt16();
            case 8: return br.ReadInt32();
            case 9: return br.ReadInt64();
            case 11: return br.ReadSingle();
            default: throw new InvalidDataException("primitive type " + pt);
        }
    }

    private static NrbfNode ArrayRecord(NrbfDoc d, BinaryReader br)
    {
        int id = br.ReadInt32();
        byte arrayType = br.ReadByte();
        int rank = br.ReadInt32();
        int len = 1;
        for (int i = 0; i < rank; i++) len *= br.ReadInt32();
        if (arrayType > 2 || rank != 1) throw new InvalidDataException("array shape not used by writer");
        byte bt = br.ReadByte();
        string? cls = null;
        switch (bt)
        {
            case 0: br.ReadByte(); break;
            case 3: cls = br.ReadString(); break;
            case 4: cls = br.ReadString(); br.ReadInt32(); break;
            case 7: br.ReadByte(); break;
        }
        NrbfNode n = Declare(d, new NrbfNode { Code = 7, Id = id, ClassName = cls, Length = len });
        Elements(d, br, n);
        return n;
    }

    private static void Elements(NrbfDoc d, BinaryReader br, NrbfNode arr)
    {
        byte prev = 0;
        while (arr.Elements.Count < arr.Length)
        {
            byte code = br.ReadByte();
            object? v = Record(d, br, code);
            if (v is NrbfNullRun run)
            {
                if (run.Count < 2) d.Problems.Add("13 null run with count < 2");
                arr.NullRuns.Add(run.Count);
                for (int i = 0; i < run.Count; i++) arr.Elements.Add(null);
            }
            else if (code == 10)
            {
                if (prev == 10) d.Problems.Add("adjacent single nulls (must be one 13)");
                arr.NullRuns.Add(1);
                arr.Elements.Add(null);
            }
            else arr.Elements.Add(v);
            prev = code;
        }
        if (arr.Elements.Count != arr.Length) d.Problems.Add("array elements overrun length");
    }

    private static NrbfNode Declare(NrbfDoc d, NrbfNode n)
    {
        if (d.ById.ContainsKey(n.Id) || d.Libraries.ContainsKey(n.Id)) d.Problems.Add("duplicate id " + n.Id);
        d.ById[n.Id] = n;
        d.All.Add(n);
        return n;
    }
}
