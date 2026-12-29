// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using System.Text;
using OpenTurzx.Core.Turtheme;
using Xunit;
using Xunit.Abstractions;

namespace OpenTurzx.Core.Tests.Turtheme;

/// <summary>TDD tests for TurthemeWriter (spec S04 sec 2, 5, 7: T03, T05, T15 write half).</summary>
public class TurthemeWriterTests
{
    private readonly ITestOutputHelper _output;
    public TurthemeWriterTests(ITestOutputHelper output) => _output = output;

    // Shared fixture helpers: reuse the private static builders of TurthemeReaderTests via reflection.
    private static readonly BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Static;
    private static T Call<T>(string name, params object?[] args) =>
        (T)typeof(TurthemeReaderTests).GetMethod(name, Priv)!.Invoke(null, args)!;

    private static byte[] T02Bytes(out TurthemeTheme model)
    {
        TurthemeItem[] full = Call<TurthemeItem[]>("FullItems");
        var strip = typeof(TurthemeReaderTests).GetMethod("Strip", Priv)!;
        TurthemeItem[] items = full.Select(i => (TurthemeItem)strip.Invoke(null, new object[] { i, "4.1.1.2" })!).ToArray();
        byte[] data = Call<byte[]>("BuildThemeFile", "4.1.1.2", "Items Theme", 960, 320, false, 30, items);
        using var ms = new MemoryStream(data);
        model = TurthemeReader.Read(ms);
        return data;
    }

    private static byte[] WriteBytes(TurthemeTheme t)
    {
        using var ms = new MemoryStream();
        TurthemeWriter.Write(t, ms);
        return ms.ToArray();
    }

    private static TurthemeTheme ReadBytes(byte[] d)
    {
        using var ms = new MemoryStream(d);
        return TurthemeReader.Read(ms);
    }

    private static int IndexOf(byte[] data, byte[] needle, int from = 0)
    {
        for (int i = from; i <= data.Length - needle.Length; i++)
            if (data.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        return -1;
    }

    private static int IndexOf(byte[] data, string s) => IndexOf(data, Encoding.UTF8.GetBytes(s));

    private static void DeepEqual(object? exp, object? act, string path)
    {
        if (exp is null || act is null)
        {
            Assert.True(exp is null && act is null, path + ": null mismatch");
            return;
        }
        Type t = exp.GetType();
        Assert.True(t == act.GetType(), path + ": type mismatch");
        if (exp is string || t.IsValueType) { Assert.True(exp.Equals(act), path + ": " + exp + " != " + act); return; }
        if (exp is byte[] eb) { Assert.Equal(eb, (byte[])act); return; }
        if (exp is IEnumerable<string> es) { Assert.Equal(es, (IEnumerable<string>)act); return; }
        if (exp is System.Collections.IEnumerable ie)
        {
            var el = ie.Cast<object?>().ToList();
            var al = ((System.Collections.IEnumerable)act).Cast<object?>().ToList();
            Assert.Equal(el.Count, al.Count);
            for (int i = 0; i < el.Count; i++) DeepEqual(el[i], al[i], path + "[" + i + "]");
            return;
        }
        foreach (var p in t.GetProperties())
            if (p.GetIndexParameters().Length == 0 && p.Name != "SourceVersion")   // provenance metadata, not content (CEO ruling)
                DeepEqual(p.GetValue(exp), p.GetValue(act), path + "." + p.Name);
    }

    [Fact]
    public void T03_Write_layout()
    {
        T02Bytes(out TurthemeTheme model);
        byte[] w = WriteBytes(model);

        byte[] header = { 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0, 0, 0, 0, 0 };
        Assert.True(w.Length > 17);
        Assert.Equal(header, w.Take(17).ToArray());
        Assert.Equal(0x0B, w[^1]);

        int l2 = IndexOf(w, new byte[] { 0x0C, 2, 0, 0, 0 });
        int l3 = IndexOf(w, new byte[] { 0x0C, 3, 0, 0, 0 });
        int l4 = IndexOf(w, new byte[] { 0x0C, 4, 0, 0, 0 });
        Assert.True(l2 == 17, "library 2 right after header");
        Assert.True(l3 > l2 && l4 > l3, "libraries ordered 2,3,4");
        int theme = IndexOf(w, "UsbMonitorL.Theme");
        Assert.True(theme > l4, "Theme record after libraries 2-4");
        Assert.Equal(new byte[] { 5, 1, 0, 0, 0 }, w.Skip(theme - 1 - 5).Take(5).ToArray());

        Assert.True(IndexOf(w, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null") >= 0);
        Assert.True(IndexOf(w, "System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a") >= 0);
        Assert.True(IndexOf(w, "WindowsBase, Version=3.0.0.0, Culture=Neutral, PublicKeyToken=31bf3856ad364e35") >= 0);

        int nm = IndexOf(w, "<setColor>k__BackingField");
        Assert.True(nm > theme);
        Assert.True(IndexOf(w, "<IsChanged>k__BackingField") < 0);
        Assert.True(nm - theme < 40, "setColor is the first member name after class name");
    }

    [Fact]
    public void T04_Write_record_kinds()
    {
        T02Bytes(out TurthemeTheme model);
        NrbfDoc d = NrbfWalker.Walk(WriteBytes(model with { Name = "" }));
        var sec2 = new HashSet<byte> { 0, 1, 4, 5, 6, 7, 9, 10, 11, 12, 13, 15, 17 };

        // Repeated class instances are ClassWithId (1); only the first instance of a class is a 5/4 record.
        Assert.Equal(d.ClassDefs.Count, d.ClassDefs.Distinct().Count());
        Assert.True(d.Codes.IsSubsetOf(sec2), "record code outside sec 2");
        // Strings: inline 6 at first use, never top-level; each value is written once, repeats are 9 (rule 2).
        Assert.DoesNotContain((byte)6, d.TopLevel);
        var texts = d.All.Where(n => n.Code == 6).Select(n => n.Text).ToList();
        Assert.Equal(texts.Count, texts.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("", texts);
        // Ids unique across one counter; 13 runs >= 2; no adjacent single nulls; array lengths honoured.
        Assert.Empty(d.Problems);
        // Structs carry negative ids; every other object id is positive (rule 5).
        var structs = d.All.Where(n => n.ClassName is "System.Drawing.Color" or "System.Drawing.Rectangle").ToList();
        Assert.NotEmpty(structs);
        Assert.True(structs.All(s => s.Id < 0), "struct id must be negative");
        Assert.True(d.All.Where(n => !structs.Contains(n)).All(n => n.Id > 0), "non-struct id must be positive");
        // Item array: length = capacity (8 for 6 items); trailing nulls as one 13 with count 2 (rule 8).
        NrbfNode? items = d.All.FirstOrDefault(n => n.Code == 7 && n.ClassName == "UsbMonitorL.GraphItem");
        Assert.NotNull(items);
        Assert.Equal(8, items!.Length);
        Assert.Equal(6, items.Elements.OfType<NrbfRef>().Count());
        Assert.Equal(new[] { 2 }, items.NullRuns);
        // SimpleMonitor is non-null with _busyCount = 0 (rule 6).
        NrbfNode? mon = d.All.FirstOrDefault(n => n.ClassName?.Contains("SimpleMonitor") == true);
        Assert.NotNull(mon);
        Assert.Equal(0, (int)mon!.Members.Single(m => m.Name == "_busyCount").Value!);
        // Queue<string>: _head 0, _tail = _size mod capacity (rule 11).
        var queues = d.All.Where(n => n.ClassName?.StartsWith("System.Collections.Generic.Queue") == true).ToList();
        Assert.NotEmpty(queues);
        foreach (NrbfNode q in queues)
        {
            var arr = (NrbfNode)d.Resolve(q.Members.Single(m => m.Name == "_array").Value)!;
            int size = (int)q.Members.Single(m => m.Name == "_size").Value!;
            Assert.Equal(0, (int)q.Members.Single(m => m.Name == "_head").Value!);
            Assert.Equal(size % arr.Length, (int)q.Members.Single(m => m.Name == "_tail").Value!);
        }
        // Null is ObjectNull (10); "" is a real string.
        Assert.NotNull(d.Root);
        Assert.Null(d.Root!.Members.Single(m => m.Name == "<aidaLoadMark>k__BackingField").Value);
        var nameNode = (NrbfNode)d.Resolve(d.Root.Members.Single(m => m.Name == "<name>k__BackingField").Value)!;
        Assert.Equal("", nameNode.Text);
    }

    [Fact]
    public void T05_Roundtrip_model_bytes_model()
    {
        T02Bytes(out TurthemeTheme model);
        TurthemeTheme back = ReadBytes(WriteBytes(model));
        Assert.Equal(6, back.Items.Count);
        DeepEqual(model, back, "Theme");
    }

    [Fact]
    public void T05_Roundtrip_bytes_exact()
    {
        byte[] orig = T02Bytes(out TurthemeTheme model);
        byte[] w = WriteBytes(model);
        Assert.Equal(orig.Length, w.Length);
        Assert.Equal(orig, w);
        Assert.Equal(w, WriteBytes(ReadBytes(w)));
    }

    [Fact]
    public void T05_Roundtrip_null_vs_empty_string()
    {
        T02Bytes(out TurthemeTheme model);
        TurthemeTheme ra = ReadBytes(WriteBytes(model with { Name = "" }));
        TurthemeTheme rb = ReadBytes(WriteBytes(model with { Name = null }));
        Assert.Equal("", ra.Name);
        Assert.Null(rb.Name);
    }

    [Fact]
    public void U2_Write_clock_throws_W_CLOCK_before_first_byte()
    {
        // Spec S04 sec 5 rule U2: a TurthemeClock has no writer shape; fail loudly before any byte is written.
        T02Bytes(out TurthemeTheme model);
        var clock = new TurthemeClock { TypeName = "Clock", DisplayName = "Item Clock", PosX = 16, PosY = 17, Hide = true, Enabled = true };
        TurthemeTheme withClock = model with { Items = new TurthemeItem[] { clock } };
        using var ms = new MemoryStream();
        var ex = Assert.Throws<NotSupportedException>(() => TurthemeWriter.Write(withClock, ms));
        Assert.StartsWith("W-CLOCK:", ex.Message);
        Assert.Equal(0, ms.Length);
    }

    [Fact]
    public void T04b_Fixture_bytes_walk_conformant()
    {
        // Walker conformance on the BuildThemeFile fixture bytes (4.1.1.2, FullItems): record shape only.
        byte[] fixture = T02Bytes(out _);
        NrbfDoc d = NrbfWalker.Walk(fixture);
        var sec2 = new HashSet<byte> { 0, 1, 4, 5, 6, 7, 9, 10, 11, 12, 13, 15, 17 };
        Assert.Empty(d.Problems);
        Assert.True(d.Codes.IsSubsetOf(sec2), "record code outside sec 2");
        Assert.Equal((byte)11, d.TopLevel[^1]);
        Assert.NotNull(d.Root);
        Assert.Equal("UsbMonitorL.Theme", d.Root!.ClassName);
        Assert.NotEmpty(d.All);
    }

    [CorpusFact]
    public void T15_Corpus_roundtrip()
    {
        // Sec 7 T15 3-way: Passed (exact semantic round trip), ExpectedLossy (W-CLOCK, rule U2), Failed (everything else).
        string dir = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS")!;
        string[] files = Directory.GetFiles(dir, "*.turtheme", SearchOption.AllDirectories);
        Assert.True(files.Length > 0, "corpus empty");
        int passed = 0, lossy = 0;
        var failures = new List<string>();
        foreach (string f in files)
        {
            string name = Path.GetFileName(f);
            try
            {
                TurthemeTheme m1 = ReadBytes(File.ReadAllBytes(f));
                if (m1.Items.Any(i => i is TurthemeClock))
                {
                    var ex = Assert.Throws<NotSupportedException>(() => WriteBytes(m1));
                    Assert.StartsWith("W-CLOCK:", ex.Message);
                    lossy++;
                    continue;
                }
                byte[] w1 = WriteBytes(m1);
                TurthemeTheme m2 = ReadBytes(w1);
                DeepEqual(m1, m2, "Theme");   // semantic round trip (no comparison with the original bytes)
                byte[] w2 = WriteBytes(m2);
                if (!w1.AsSpan().SequenceEqual(w2)) { failures.Add(name + ": second write differs"); continue; }
                passed++;
            }
            catch (Exception e) { failures.Add(name + ": " + e.GetType().Name + " " + e.Message); }
        }
        int total = files.Length;
        _output.WriteLine("T15 Total=" + total + " Passed=" + passed + " ExpectedLossy=" + lossy + " Failed=" + failures.Count);
        Assert.True(failures.Count == 0 && passed + lossy == total,
            "T15 Total=" + total + " Passed=" + passed + " ExpectedLossy=" + lossy + " Failed=" + failures.Count
            + " | " + string.Join(" | ", failures.Take(5)));
    }
}
