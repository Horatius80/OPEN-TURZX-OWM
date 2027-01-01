// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenTurzx.Cli;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;
using Xunit.Abstractions;

namespace OpenTurzx.Core.Tests.Cli;

/// <summary>TDD RED for S05 sec 8 C26-C31 and C33 (otconv CLI, in-process via OtconvApp.Run). Spec sec 1.2, 1.3, 6, 7, 8.</summary>
public sealed class OtconvCliTests : IDisposable
{
    /// <summary>Error codes of sec 6.2 plus E-IN-IO (sec 1.2 input read failure).</summary>
    private static readonly string[] AllowedErrorCodes =
    {
        "E-NOT-TURTHEME", "E-NOT-OTHEME", "E-CANVAS", "E-RANGE", "E-ASSET-FORMAT", "E-ASSET-LIMIT",
        "E-TOO-LARGE", "E-OUT-EXISTS", "E-OUT-IS-INPUT", "E-OUT-IO", "E-STRICT", "E-INTERNAL", "E-IN-IO",
    };

    private readonly OtconvTempDir _t = new();
    private readonly ITestOutputHelper _output;

    public OtconvCliTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _t.Dispose();

    private static (int Exit, string Stdout, string Stderr) Run(params string[] args) => OtconvTestEnv.Run(args);

    private static string StripDuration(string json) => Regex.Replace(json, "\"durationMs\": \\d+", "\"durationMs\": 0");

    // ---- C26: inputs never modified (sec 1.3) ----

    [Fact]
    public void C26_Inputs_keep_sha256_and_mtime_in_every_mode()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        string ot = _t.WriteFile("in/b.otheme", OtconvTestEnv.MinimalOpenTheme("B"));
        string bad = _t.WriteFile("in/bad.turtheme", OtconvTestEnv.JunkBytes());
        string[] inputs = { tur, ot, bad };
        var before = inputs.Select(f => (Sha: OtconvTestEnv.Sha256(f), Mtime: File.GetLastWriteTimeUtc(f))).ToArray();

        Assert.Equal(0, Run(tur, "--out-dir", _t.Under("o1")).Exit);                 // success tur -> ot
        Assert.Equal(0, Run(ot, "--out-dir", _t.Under("o2")).Exit);                  // success ot -> tur
        Assert.Equal(2, Run(bad, "--out-dir", _t.Under("o3")).Exit);                 // failure (E-NOT-TURTHEME)
        Assert.Equal(0, Run(tur, "--dry-run", "--out-dir", _t.Under("o4")).Exit);    // dry run
        Run(tur, "--strict", "--out-dir", _t.Under("o5"));                           // strict
        Run(_t.Under("in"), "--batch", "--out-dir", _t.Under("o6"));                 // batch
        Assert.Equal(5, Run(tur, "-o", tur).Exit);                                   // E-OUT-IS-INPUT, nothing written

        for (int i = 0; i < inputs.Length; i++)
        {
            Assert.Equal(before[i].Sha, OtconvTestEnv.Sha256(inputs[i]));
            Assert.Equal(before[i].Mtime, File.GetLastWriteTimeUtc(inputs[i]));
        }
    }

    // ---- C27: dry run (sec 1.2, 6.4) ----

    [Fact]
    public void C27_Dry_run_writes_no_output_and_report_hash_matches_real_run()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        string realOut = _t.Under("real");
        string dryOut = _t.Under("dry");
        string realReport = _t.Under("real-report.json");
        string dryReport = _t.Under("dry-report.json");

        var real = Run(tur, "--out-dir", realOut, "--report", realReport);
        Assert.Equal(0, real.Exit);
        string realFile = Path.Combine(realOut, "a.otheme");
        Assert.True(File.Exists(realFile));

        var dry = Run(tur, "--dry-run", "--out-dir", dryOut, "--report", dryReport);
        Assert.Equal(real.Exit, dry.Exit);
        Assert.False(Directory.Exists(dryOut) && Directory.GetFileSystemEntries(dryOut).Length > 0);
        Assert.Equal(
            new[] { Path.GetFullPath(tur) },
            Directory.GetFiles(_t.Under("in")).Select(p => Path.GetFullPath(p)).ToArray());

        using JsonDocument doc = OtconvTestEnv.ReadReport(dryReport);
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        JsonElement f0 = doc.RootElement.GetProperty("files")[0];
        Assert.Equal(JsonValueKind.Null, f0.GetProperty("output").ValueKind);
        Assert.Equal(OtconvTestEnv.Sha256(realFile), f0.GetProperty("outputSha256").GetString());
    }

    // ---- C28: exit codes (sec 6.1) ----

    [Fact]
    public void C28_Exit_0_for_converted_file()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        string o = _t.Under("o");
        Assert.Equal(0, Run(tur, "--out-dir", o).Exit);
        Assert.True(File.Exists(Path.Combine(o, "a.otheme")));
    }

    [Fact]
    public void C28_Exit_1_for_usage_errors()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        Assert.Equal(1, Run(tur, "--no-such-option").Exit);
        Assert.Equal(1, Run(tur, "--to", "turtheme").Exit);                              // direction/extension mismatch
        Assert.Equal(1, Run(_t.Under("in"), "--batch", "-o", _t.Under("x.otheme")).Exit); // -o with --batch
        Assert.Equal(1, Run(_t.Under("empty"), "--batch").Exit);                          // empty folder
    }

    [Fact]
    public void C28_Exit_2_for_corrupt_turtheme_and_invalid_otheme()
    {
        string badTur = _t.WriteFile("in/bad.turtheme", OtconvTestEnv.JunkBytes());
        string badOt = _t.WriteFile("in/bad.otheme", OtconvTestEnv.JunkBytes());
        Assert.Equal(2, Run(badTur, "--out-dir", _t.Under("o1")).Exit);
        Assert.Equal(2, Run(badOt, "--out-dir", _t.Under("o2")).Exit);
    }

    [Fact]
    public void C28_Exit_3_for_batch_with_good_and_corrupt_files()
    {
        _t.WriteFile("mix/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        _t.WriteFile("mix/b.turtheme", OtconvTestEnv.MinimalTurtheme("B"));
        _t.WriteFile("mix/c.turtheme", OtconvTestEnv.JunkBytes());
        string o = _t.Under("o");
        Assert.Equal(3, Run(_t.Under("mix"), "--batch", "--out-dir", o).Exit);
        Assert.True(File.Exists(Path.Combine(o, "a.otheme")));
        Assert.True(File.Exists(Path.Combine(o, "b.otheme")));
    }

    [Fact]
    public void C28_Exit_4_for_strict_with_warning_or_loss()
    {
        // Fixture needs a tur element that yields a loss on tur -> ot (spec C16 excludes Clock from byte-exact round trip). Q2.
        string tur = _t.WriteFile("in/clock.turtheme", OtconvTestEnv.MinimalTurtheme("Clock", new TurthemeGraphItem { TypeName = "GraphClock" }));
        string o = _t.Under("o");
        Assert.Equal(4, Run(tur, "--strict", "--out-dir", o).Exit);
        Assert.False(File.Exists(Path.Combine(o, "clock.otheme")));
    }

    [Fact]
    public void C28_Exit_5_for_existing_output_without_overwrite_then_atomic_replace()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        string existing = _t.WriteFile("out/a.otheme", Encoding.ASCII.GetBytes("OLD"));
        Assert.Equal(5, Run(tur, "--out-dir", _t.Under("out")).Exit);
        Assert.Equal("OLD", Encoding.ASCII.GetString(File.ReadAllBytes(existing)));

        Assert.Equal(0, Run(tur, "--overwrite", "--out-dir", _t.Under("out")).Exit);
        Assert.NotEqual("OLD", Encoding.ASCII.GetString(File.ReadAllBytes(existing)));
    }

    [Fact]
    public void C28_Exit_70_for_injected_internal_fault()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        OtconvTestHooks.BeforeRename = _ => throw new InvalidOperationException("injected internal fault");
        try
        {
            Assert.Equal(70, Run(tur, "--out-dir", _t.Under("o")).Exit);
        }
        finally
        {
            OtconvTestHooks.BeforeRename = null;
        }
    }

    // ---- C29: batch (sec 1.2, 7) ----

    [Fact]
    public void C29_Batch_non_recursive_recursive_order_and_determinism()
    {
        _t.WriteFile("src/a.turtheme", OtconvTestEnv.MinimalTurtheme("A"));
        _t.WriteFile("src/b.turtheme", OtconvTestEnv.MinimalTurtheme("B"));
        _t.WriteFile("src/c.turtheme", OtconvTestEnv.MinimalTurtheme("C"));
        _t.WriteFile("src/d.otheme", OtconvTestEnv.MinimalOpenTheme("D"));
        _t.WriteFile("src/e.otheme", OtconvTestEnv.MinimalOpenTheme("E"));
        _t.WriteFile("src/notes.txt", Encoding.UTF8.GetBytes("not a theme"));
        _t.WriteFile("src/sub/f.turtheme", OtconvTestEnv.MinimalTurtheme("F"));
        string src = _t.Under("src");

        string flat = _t.Under("flat");
        Assert.Equal(0, Run(src, "--batch", "--out-dir", flat).Exit);
        Assert.Equal(5, Directory.GetFiles(flat).Length);
        Assert.False(File.Exists(Path.Combine(flat, "f.otheme")));

        string deep = _t.Under("deep");
        string rep1 = _t.Under("rep1.json");
        Assert.Equal(0, Run(src, "--batch", "--recursive", "--out-dir", deep, "--report", rep1).Exit);
        Assert.Equal(6, Directory.GetFiles(deep, "*", SearchOption.AllDirectories).Length);
        Assert.True(File.Exists(Path.Combine(deep, "sub", "f.otheme")));

        string[] expectedOrder = { "a.turtheme", "b.turtheme", "c.turtheme", "d.otheme", "e.otheme", "sub/f.turtheme" };
        using (JsonDocument doc = OtconvTestEnv.ReadReport(rep1))
        {
            JsonElement files = doc.RootElement.GetProperty("files");
            Assert.Equal(expectedOrder.Length, files.GetArrayLength());
            for (int i = 0; i < expectedOrder.Length; i++)
                Assert.EndsWith(expectedOrder[i], files[i].GetProperty("input").GetString()!.Replace('\\', '/'));
        }

        // Determinism: second run into the same folder gives identical bytes and report (except durationMs).
        var first = Directory.GetFiles(deep, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(deep, f), File.ReadAllBytes);
        string firstReport = StripDuration(File.ReadAllText(rep1));
        Directory.Delete(deep, true);
        string rep2 = _t.Under("rep2.json");
        Assert.Equal(0, Run(src, "--batch", "--recursive", "--out-dir", deep, "--report", rep2).Exit);
        foreach (var kv in first)
            Assert.Equal(kv.Value, File.ReadAllBytes(Path.Combine(deep, kv.Key)));
        Assert.Equal(firstReport, StripDuration(File.ReadAllText(rep2)));
    }

    // ---- C30: report schema (sec 6.4) ----

    [Fact]
    public void C30_Report_matches_section_6_4_schema_for_combined_run()
    {
        string src = _t.Under("src30");
        _t.WriteFile("src30/ok.turtheme", OtconvTestEnv.MinimalTurtheme("OK"));
        _t.WriteFile("src30/bad.turtheme", OtconvTestEnv.JunkBytes());
        _t.WriteFile("src30/conflict.turtheme", OtconvTestEnv.MinimalTurtheme("C"));
        string outDir = _t.Under("out30");
        _t.WriteFile("out30/conflict.otheme", Encoding.ASCII.GetBytes("EXISTING"));
        string rep = _t.Under("report30.json");

        var result = Run(src, "--batch", "--out-dir", outDir, "--report", rep);
        Assert.Equal(3, result.Exit);                                   // Q3: precedence of E-* vs exit 5 in batch

        byte[] raw = File.ReadAllBytes(rep);
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "report must not have a BOM");
        Assert.DoesNotContain((byte)'\r', raw);
        Assert.Contains("\n  \"tool\": \"otconv\"", Encoding.UTF8.GetString(raw));

        using JsonDocument doc = JsonDocument.Parse(raw);
        JsonElement root = doc.RootElement;
        Assert.Equal("otconv", root.GetProperty("tool").GetString());
        Assert.Equal("1.0", root.GetProperty("reportVersion").GetString());
        Assert.False(root.GetProperty("dryRun").GetBoolean());
        JsonElement opt = root.GetProperty("options");
        foreach (string k in new[] { "to", "target", "strict", "lenient", "noLegacy", "bundleVideo" })
            Assert.True(opt.TryGetProperty(k, out _), "options." + k);

        JsonElement sum = root.GetProperty("summary");
        foreach (string k in new[] { "total", "ok", "okWithWarnings", "failed", "failedStrict", "warnings", "losses", "exitCode" })
            Assert.True(sum.TryGetProperty(k, out _), "summary." + k);
        Assert.Equal(3, sum.GetProperty("total").GetInt32());
        Assert.Equal(1, sum.GetProperty("ok").GetInt32());
        Assert.Equal(2, sum.GetProperty("failed").GetInt32());
        Assert.Equal(result.Exit, sum.GetProperty("exitCode").GetInt32());

        JsonElement files = root.GetProperty("files");
        Assert.Equal(3, files.GetArrayLength());
        foreach (JsonElement f in files.EnumerateArray())
        {
            foreach (string k in new[] { "input", "inputSha256", "direction", "output", "outputSha256", "status", "sourceVersion",
                         "targetVersion", "elements", "assets", "error", "warnings", "losses", "infos", "durationMs" })
                Assert.True(f.TryGetProperty(k, out _), "files[]." + k);

            string input = f.GetProperty("input").GetString()!;
            Assert.Equal(OtconvTestEnv.Sha256(Path.Combine(src, Path.GetFileName(input))), f.GetProperty("inputSha256").GetString());

            string status = f.GetProperty("status").GetString()!;
            Assert.Contains(status, new[] { "ok", "warn", "failed", "failed-strict" });
            if (status == "failed")
            {
                Assert.Equal(JsonValueKind.Null, f.GetProperty("output").ValueKind);
                Assert.Contains(f.GetProperty("error").GetProperty("code").GetString()!, AllowedErrorCodes);
            }
            if (status is "ok" or "warn")
            {
                // sec 6.4: a successfully converted file reports its tur-side version, element counts and asset stats.
                Assert.Equal(JsonValueKind.String, f.GetProperty("sourceVersion").ValueKind);
                Assert.Equal(JsonValueKind.Object, f.GetProperty("elements").ValueKind);
                Assert.Equal(JsonValueKind.Number, f.GetProperty("elements").GetProperty("in").ValueKind);
                Assert.Equal(JsonValueKind.Number, f.GetProperty("elements").GetProperty("out").ValueKind);
                Assert.Equal(JsonValueKind.Object, f.GetProperty("assets").ValueKind);
            }
            foreach (JsonElement w in f.GetProperty("warnings").EnumerateArray())
            {
                Assert.Matches("^W-[A-Z0-9-]+$", w.GetProperty("code").GetString()!);
                AssertZeroBasedElementRelation(w);
            }
            foreach (JsonElement l in f.GetProperty("losses").EnumerateArray())
            {
                Assert.Matches("^W-LOSS-[A-Z0-9-]+$", l.GetProperty("code").GetString()!);
                AssertZeroBasedElementRelation(l);
            }
            foreach (JsonElement n in f.GetProperty("infos").EnumerateArray())
                AssertZeroBasedElementRelation(n);
        }
    }

    [Fact]
    public void C30_Element_scoped_losses_use_zero_based_index_and_matching_id()
    {
        // GraphClock item yields an element-scoped loss on tur -> ot (see C28 fixture). Non-vacuous: must find >= 1.
        string src = _t.Under("src30b");
        _t.WriteFile("src30b/clock.turtheme", OtconvTestEnv.MinimalTurtheme("Clock", new TurthemeGraphItem { TypeName = "GraphClock" }));
        string rep = _t.Under("report30b.json");
        Run(src, "--batch", "--out-dir", _t.Under("out30b"), "--report", rep);

        using JsonDocument doc = OtconvTestEnv.ReadReport(rep);
        int scoped = 0;
        foreach (JsonElement f in doc.RootElement.GetProperty("files").EnumerateArray())
        {
            foreach (JsonElement w in f.GetProperty("warnings").EnumerateArray()) { AssertZeroBasedElementRelation(w); scoped += w.GetProperty("elementIndex").ValueKind == JsonValueKind.Null ? 0 : 1; }
            foreach (JsonElement l in f.GetProperty("losses").EnumerateArray()) { AssertZeroBasedElementRelation(l); scoped += l.GetProperty("elementIndex").ValueKind == JsonValueKind.Null ? 0 : 1; }
            foreach (JsonElement n in f.GetProperty("infos").EnumerateArray()) { AssertZeroBasedElementRelation(n); scoped += n.GetProperty("elementIndex").ValueKind == JsonValueKind.Null ? 0 : 1; }
        }
        Assert.True(scoped >= 1, "fixture must produce at least one element-scoped message");
    }

    // sec 6.4 example: elementIndex is 0-based; elementId = "e" + (elementIndex + 1) as D3 (e002 for index 1).
    private static void AssertZeroBasedElementRelation(JsonElement m)
    {
        JsonElement idx = m.GetProperty("elementIndex");
        if (idx.ValueKind == JsonValueKind.Null) return;                             // not element-scoped
        Assert.Equal(JsonValueKind.Number, idx.ValueKind);
        JsonElement id = m.GetProperty("elementId");
        Assert.Equal(JsonValueKind.String, id.ValueKind);
        Assert.Equal("e" + (idx.GetInt32() + 1).ToString("D3"), id.GetString());
    }

    // ---- C31: determinism and atomic write (sec 1.3, 7) ----

    [Fact]
    public void C31_Determinism_and_atomic_write_under_injected_failure()
    {
        string tur = _t.WriteFile("in/a.turtheme", OtconvTestEnv.MinimalTurtheme("Det"));
        string o1 = _t.Under("d1");
        string o2 = _t.Under("d2");
        Assert.Equal(0, Run(tur, "--out-dir", o1).Exit);
        Assert.Equal(0, Run(tur, "--out-dir", o2).Exit);
        Assert.Equal(File.ReadAllBytes(Path.Combine(o1, "a.otheme")), File.ReadAllBytes(Path.Combine(o2, "a.otheme")));
        using (var fs = File.OpenRead(Path.Combine(o1, "a.otheme")))
            Assert.NotNull(OpenThemeLoader.Load(fs));

        // Hook (Q4): BeforeRename throws IOException after the temp file exists, before the rename.
        string o3 = _t.Under("atomic");
        bool hookRan = false;
        OtconvTestHooks.BeforeRename = tmp =>
        {
            hookRan = true;
            throw new IOException("injected write failure at " + Path.GetFileName(tmp));
        };
        try
        {
            Assert.Equal(5, Run(tur, "--out-dir", o3).Exit);            // Q5: write failure maps to exit 5
        }
        finally
        {
            OtconvTestHooks.BeforeRename = null;
        }
        Assert.True(hookRan);
        Assert.False(Directory.Exists(o3) && Directory.GetFileSystemEntries(o3).Length > 0);

        // --overwrite: a failed replace must keep the old file intact.
        string o4 = _t.Under("keep");
        string existing = _t.WriteFile("keep/a.otheme", Encoding.ASCII.GetBytes("OLD"));
        OtconvTestHooks.BeforeRename = _ => throw new IOException("injected write failure");
        try
        {
            Assert.Equal(5, Run(tur, "--overwrite", "--out-dir", o4).Exit);
        }
        finally
        {
            OtconvTestHooks.BeforeRename = null;
        }
        Assert.Equal("OLD", Encoding.ASCII.GetString(File.ReadAllBytes(existing)));
        Assert.Single(Directory.GetFiles(o4));
    }

    // ---- C33: local corpus gate (env TURZX_THEME_CORPUS, process-scoped; skipped when unset, like T15) ----

    [CorpusFact]
    public void C33_Local_corpus_gate_batch_roundtrip_and_hashes()
    {
        string corpus = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS")!;
        string[] inputs = Directory.GetFiles(corpus, "*.turtheme", SearchOption.AllDirectories);
        Assert.NotEmpty(inputs);
        var before = inputs.ToDictionary(f => f, OtconvTestEnv.Sha256);

        string outDir = _t.Under("corpus-out");
        string rep = _t.Under("corpus-report.json");
        var run = Run(corpus, "--batch", "--recursive", "--out-dir", outDir, "--report", rep);
        Assert.Contains(run.Exit, new[] { 0, 3 });                                  // G5

        foreach (string f in inputs)                                                 // G4
            Assert.Equal(before[f], OtconvTestEnv.Sha256(f));

        int passed = 0;
        int failed = 0;
        using (JsonDocument doc = OtconvTestEnv.ReadReport(rep))
        {
            JsonElement files = doc.RootElement.GetProperty("files");
            Assert.Equal(inputs.Length, files.GetArrayLength());
            foreach (JsonElement f in files.EnumerateArray())
            {
                string status = f.GetProperty("status").GetString()!;
                if (status is "ok" or "warn")
                {
                    using var fs = File.OpenRead(f.GetProperty("output").GetString()!);
                    Assert.NotNull(OpenThemeLoader.Load(fs));                        // G3
                    passed++;
                }
                else
                {
                    Assert.Contains(f.GetProperty("error").GetProperty("code").GetString()!, AllowedErrorCodes); // G5
                    failed++;
                }
            }
        }
        Assert.Equal(inputs.Length, passed + failed);
        Console.WriteLine($"C33 Total={inputs.Length} Passed={passed} Failed={failed}");

        // G2: ot1 -> tur -> ot2 is identical to ot1.
        string backDir = _t.Under("corpus-back");
        string redoDir = _t.Under("corpus-redo");
        // Batches are recursive: outDir mirrors the corpus subfolders, so all per-file paths are
        // resolved from the corpus-relative path (not just the stem).
        string backRep = _t.Under("corpus-back-report.json");
        Assert.Contains(Run(outDir, "--batch", "--recursive", "--target", "source", "--out-dir", backDir, "--report", backRep).Exit, new[] { 0, 3 });
        Assert.Contains(Run(backDir, "--batch", "--recursive", "--out-dir", redoDir).Exit, new[] { 0, 3 });

        // G1: tur -> ot -> tur (--target source) is byte-identical to C(x) for 3.1.1.0/4.1.1.2 files without Clock.
        int g1Checked = 0;
        int g1Lossy = 0;
        int g1Failed = 0;
        var g1Details = new List<string>();
        foreach (string f in inputs)
        {
            TurthemeTheme theme;
            using (var rs = File.OpenRead(f))
                theme = TurthemeReader.Read(rs);
            if (theme.SourceVersion is not ("3.1.1.0" or "4.1.1.2"))
                continue;
            if (theme.Items.Any(i => i is TurthemeClock))
            {
                g1Lossy++;                                                           // expected-lossy (Clock is never written)
                continue;
            }

            var cx = new MemoryStream();
            TurthemeWriter.Write(theme, cx, theme.SourceVersion);
            string rel = Path.GetRelativePath(corpus, f);
            string roundTripped = Path.Combine(backDir, Path.ChangeExtension(rel, ".turtheme"));
            if (!File.Exists(roundTripped))
            {
                g1Failed++;
                g1Details.Add("missing " + rel);
                continue;
            }
            byte[] expectedBytes = cx.ToArray();
            byte[] actualBytes = File.ReadAllBytes(roundTripped);
            if (!expectedBytes.AsSpan().SequenceEqual(actualBytes))
            {
                g1Failed++;
                int at = expectedBytes.AsSpan().CommonPrefixLength(actualBytes);
                g1Details.Add($"mismatch {rel} at byte {at} (length {expectedBytes.Length} -> {actualBytes.Length})");
                continue;
            }
            g1Checked++;
        }
        Console.WriteLine($"C33 G1 checked={g1Checked} lossy={g1Lossy} failed={g1Failed}");
        _output.WriteLine($"C33 G1 checked={g1Checked} lossy={g1Lossy} failed={g1Failed}");
        Assert.True(g1Failed == 0, $"G1 failed={g1Failed}: " + string.Join("; ", g1Details.Take(5)));
        Assert.True(g1Checked > 0, "G1 needs at least one 3.1.1.0/4.1.1.2 file without Clock in the corpus");

        // G2 (spec 3.2(2), 3.4): ot1 -> tur -> ot2 must be byte-identical unless the ot->tur step
        // reported W-TARGET-FALLBACK or any W-LOSS-* code for that file. Read from the step report.
        var lossyByInput = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (JsonDocument stepDoc = OtconvTestEnv.ReadReport(backRep))
        {
            foreach (JsonElement f in stepDoc.RootElement.GetProperty("files").EnumerateArray())
            {
                bool lossy = false;
                foreach (string key in new[] { "warnings", "losses" })
                {
                    foreach (JsonElement w in f.GetProperty(key).EnumerateArray())
                    {
                        string code = w.GetProperty("code").GetString()!;
                        if (code == "W-TARGET-FALLBACK" || code.StartsWith("W-LOSS-", StringComparison.Ordinal))
                            lossy = true;
                    }
                }
                if (lossy)
                    lossyByInput.Add(Path.GetRelativePath(outDir, f.GetProperty("input").GetString()!));
            }
        }

        string[] ot1s = Directory.GetFiles(outDir, "*.otheme", SearchOption.AllDirectories);
        Assert.NotEmpty(ot1s);
        int g2Lossy = 0;
        int g2Passed = 0;
        int g2Failed = 0;
        var g2Details = new List<string>();
        foreach (string ot1 in ot1s)
        {
            string rel = Path.GetRelativePath(outDir, ot1);
            if (lossyByInput.Contains(rel))
            {
                g2Lossy++;                                                           // expected-lossy (spec 3.4)
                continue;
            }
            string ot2 = Path.Combine(redoDir, rel);
            if (!File.Exists(ot2) || !File.ReadAllBytes(ot1).AsSpan().SequenceEqual(File.ReadAllBytes(ot2)))
            {
                g2Failed++;
                g2Details.Add("mismatch " + rel);
                continue;
            }
            g2Passed++;
        }
        Console.WriteLine($"C33 G2 total={ot1s.Length} lossy={g2Lossy} passed={g2Passed} failed={g2Failed}");
        _output.WriteLine($"C33 G2 total={ot1s.Length} lossy={g2Lossy} passed={g2Passed} failed={g2Failed}");
        Assert.True(g2Failed == 0, $"G2 failed={g2Failed}: " + string.Join("; ", g2Details.Take(5)));
        Assert.Equal(ot1s.Length, g2Lossy + g2Passed);
    }
}
