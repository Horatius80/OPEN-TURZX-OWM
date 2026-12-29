// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenTurzx.Core.Conversion;

namespace OpenTurzx.Cli;

public static class OtconvApp
{
    private const string TurExt = ".turtheme";
    private const string OtExt = ".otheme";

    private sealed class FileOutcome
    {
        public string Input = "";
        public string? InputSha;
        public ConvertDirection Direction;
        public string? Output;
        public string? OutputSha;
        public string Status = "failed";
        public string? ErrCode;
        public string? ErrMsg;
        public ConvertResult? Result;
        public long Ms;
        public bool IsInternal => Status == "failed" && ErrCode == "E-INTERNAL";
        public bool IsOutErr => Status == "failed" && ErrCode is not null && ErrCode.StartsWith("E-OUT-", StringComparison.Ordinal);
        public bool IsInputErr => Status == "failed" && ErrCode is not null && !IsInternal && !IsOutErr;
    }

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? usage = CliOptions.TryParse(args, out CliOptions o);
        if (usage is not null) return Usage(stderr, usage);
        try
        {
            return RunCore(o, stdout, stderr);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("E-INTERNAL: " + ex.GetType().Name + ": " + ex.Message);
            return 70;
        }
    }

    private static int Usage(TextWriter stderr, string msg)
    {
        stderr.WriteLine("otconv: " + msg);
        stderr.WriteLine("usage: otconv <input> [-o <output>] [--to otheme|turtheme] [--target 4.1.1.2|3.1.1.0|source] [--batch] [--recursive] [--out-dir <dir>] [--overwrite] [--dry-run] [--report <file.json>] [--strict] [--lenient] [--no-legacy] [--bundle-video] [--video-dir <dir>] [--quiet]");
        return 1;
    }

    private static ConvertDirection? DirectionOf(string path)
    {
        string ext = Path.GetExtension(path);
        if (ext.Equals(TurExt, StringComparison.OrdinalIgnoreCase)) return ConvertDirection.TurToOt;
        if (ext.Equals(OtExt, StringComparison.OrdinalIgnoreCase)) return ConvertDirection.OtToTur;
        return null;
    }

    private static bool Matches(CliOptions o, ConvertDirection d) =>
        o.To is null || (o.To == "otheme") == (d == ConvertDirection.TurToOt);

    private static int RunCore(CliOptions o, TextWriter stdout, TextWriter stderr)
    {
        var inputs = new List<(string Path, string Rel)>();
        string input = o.Input!;
        if (o.Batch)
        {
            if (!Directory.Exists(input)) return Usage(stderr, "batch input is not a folder: " + input);
            var opt = o.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (string f in Directory.EnumerateFiles(input, "*", opt))
            {
                ConvertDirection? d = DirectionOf(f);
                if (d is null || !Matches(o, d.Value)) continue;
                inputs.Add((f, Path.GetRelativePath(input, f).Replace('\\', '/')));
            }
            if (inputs.Count == 0) return Usage(stderr, "no theme files found in " + input);
            inputs.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        }
        else
        {
            if (Directory.Exists(input)) return Usage(stderr, "input is a folder (use --batch): " + input);
            if (!File.Exists(input)) return Usage(stderr, "input not found: " + input);
            ConvertDirection? d = DirectionOf(input);
            if (d is null) return Usage(stderr, "input must be .turtheme or .otheme");
            if (!Matches(o, d.Value)) return Usage(stderr, "--to does not match the input extension");
            inputs.Add((input, Path.GetFileName(input)));
        }

        var inputSet = new HashSet<string>(inputs.Select(i => Path.GetFullPath(i.Path)), StringComparer.OrdinalIgnoreCase);
        var outcomes = new List<FileOutcome>();
        foreach (var (path, rel) in inputs)
            outcomes.Add(ConvertOne(o, path, rel, inputSet));

        foreach (FileOutcome f in outcomes)
        {
            int w = f.Result?.Warnings.Count ?? 0, l = f.Result?.Losses.Count ?? 0;
            bool ok = f.Status is "ok" or "warn";
            if (o.Quiet && ok) continue;
            string tag = f.Status == "ok" ? "OK" : f.Status == "warn" ? "WARN" : "FAIL";
            string line = $"{tag} {f.Input} -> {f.Output ?? "-"} ({w} warnings, {l} losses)";
            if (!ok && f.ErrCode is not null) line += " " + f.ErrCode;
            (ok ? stdout : stderr).WriteLine(line);
        }
        int nOk = outcomes.Count(f => f.Status is "ok" or "warn");
        stdout.WriteLine($"converted {nOk}/{outcomes.Count}, failed {outcomes.Count - nOk}");

        int exit = ExitCode(outcomes);
        if (o.Report is not null && WriteReport(o, outcomes, exit, inputSet, stderr) != 0 && exit != 70)
            exit = 5;
        return exit;
    }

    // Precedence 1 > 70 > 2 > 5 > 3 > 4 > 0 (S05 6.1, CEO Q3): 2 only when every file failed.
    private static int ExitCode(List<FileOutcome> f)
    {
        if (f.Any(x => x.IsInternal)) return 70;
        if (f.Any(x => x.IsInputErr))
            return f.All(x => x.Status is "failed" or "failed-strict") ? 2 : 3;
        if (f.Any(x => x.IsOutErr)) return 5;
        if (f.Any(x => x.Status == "failed-strict")) return 4;
        return 0;
    }

    private static string OutputPath(CliOptions o, string path, string rel, ConvertDirection d)
    {
        if (!o.Batch && o.Output is not null) return o.Output;
        string name = Path.GetFileNameWithoutExtension(path) + (d == ConvertDirection.TurToOt ? OtExt : TurExt);
        string relDir = o.Batch && o.Recursive ? (Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar)) ?? "") : "";
        string baseDir = o.OutDir ?? (o.Batch ? o.Input! : (Path.GetDirectoryName(Path.GetFullPath(path)) ?? "."));
        if (o.OutDir is null && o.Batch) relDir = Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        return Path.Combine(baseDir, relDir, name);
    }

    private static FileOutcome ConvertOne(CliOptions o, string path, string rel, HashSet<string> inputSet)
    {
        var sw = Stopwatch.StartNew();
        string shown = o.Batch ? Path.Combine(o.Input!, rel.Replace('/', Path.DirectorySeparatorChar)) : path;
        var f = new FileOutcome { Input = shown.Replace('\\', '/'), Direction = DirectionOf(path)!.Value };
        string? tmp = null;
        try
        {
            byte[] bytes;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                bytes = ms.ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                f.ErrCode = "E-IN-IO";
                f.ErrMsg = ex.Message;
                return f;
            }
            f.InputSha = Hex(bytes);

            var res = ThemeConverter.Convert(bytes, f.Direction, new ConvertOptions
            {
                Target = o.Target,
                Lenient = o.Lenient,
                NoLegacy = o.NoLegacy,
                BundleVideo = o.BundleVideo,
                Strict = o.Strict,
                InputDirectory = Path.GetDirectoryName(Path.GetFullPath(path)),
                VideoDirectory = o.VideoDir,
            });
            f.Result = res;
            if (res.Status == ConvertStatus.Failed || res.OutputBytes is null && res.Status != ConvertStatus.FailedStrict)
            {
                var e = res.Errors.FirstOrDefault();
                f.ErrCode = e?.Code ?? "E-INTERNAL";
                f.ErrMsg = e?.Message ?? "no output";
                return f;
            }
            if (res.Status == ConvertStatus.FailedStrict)
            {
                f.Status = "failed-strict";
                f.ErrCode = "E-STRICT";
                f.ErrMsg = "warnings or losses present with --strict";
                return f;
            }

            string dest = OutputPath(o, path, rel, f.Direction);
            string full = Path.GetFullPath(dest);
            if (inputSet.Contains(full))
            {
                f.ErrCode = "E-OUT-IS-INPUT";
                f.ErrMsg = "output path equals an input path";
                return f;
            }
            if (File.Exists(full) && !o.Overwrite)
            {
                f.ErrCode = "E-OUT-EXISTS";
                f.ErrMsg = "output exists (use --overwrite): " + dest;
                return f;
            }
            byte[] outBytes = res.OutputBytes!;
            if (!o.DryRun)
            {
                try
                {
                    string dir = Path.GetDirectoryName(full)!;
                    Directory.CreateDirectory(dir);
                    tmp = Path.Combine(dir, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(outBytes, 0, outBytes.Length);
                        fs.Flush(true);
                    }
                    OtconvTestHooks.BeforeRename?.Invoke(tmp);
                    File.Move(tmp, full, o.Overwrite);
                    tmp = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    f.ErrCode = "E-OUT-IO";
                    f.ErrMsg = ex.Message;
                    return f;
                }
                f.Output = dest.Replace('\\', '/');
            }
            f.OutputSha = Hex(outBytes);
            f.Status = res.Status == ConvertStatus.Warn ? "warn" : "ok";
            return f;
        }
        catch (Exception ex)
        {
            f.Status = "failed";
            f.Output = null;
            f.OutputSha = null;
            f.ErrCode = "E-INTERNAL";
            f.ErrMsg = ex.GetType().Name + ": " + ex.Message;
            return f;
        }
        finally
        {
            if (tmp is not null)
            {
                try { File.Delete(tmp); } catch (Exception) { /* best effort */ }
            }
            sw.Stop();
            f.Ms = sw.ElapsedMilliseconds;
        }
    }

    private static string Hex(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    private static int WriteReport(CliOptions o, List<FileOutcome> files, int exit, HashSet<string> inputSet, TextWriter stderr)
    {
        string full = Path.GetFullPath(o.Report!);
        if (inputSet.Contains(full))
        {
            stderr.WriteLine("E-OUT-IS-INPUT: report path equals an input path");
            return 5;
        }
        try
        {
            using var ms = new MemoryStream();
            var jo = new JsonWriterOptions
            {
                Indented = true,
                NewLine = "\n",
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            using (var w = new Utf8JsonWriter(ms, jo))
            {
                w.WriteStartObject();
                w.WriteString("tool", "otconv");
                w.WriteString("reportVersion", "1.0");
                w.WriteBoolean("dryRun", o.DryRun);
                w.WriteStartObject("options");
                w.WriteString("to", o.To);
                w.WriteString("target", o.Target);
                w.WriteBoolean("strict", o.Strict);
                w.WriteBoolean("lenient", o.Lenient);
                w.WriteBoolean("noLegacy", o.NoLegacy);
                w.WriteBoolean("bundleVideo", o.BundleVideo);
                w.WriteEndObject();
                w.WriteStartObject("summary");
                w.WriteNumber("total", files.Count);
                w.WriteNumber("ok", files.Count(f => f.Status is "ok" or "warn"));
                w.WriteNumber("okWithWarnings", files.Count(f => f.Status == "warn"));
                w.WriteNumber("failed", files.Count(f => f.Status == "failed"));
                w.WriteNumber("failedStrict", files.Count(f => f.Status == "failed-strict"));
                w.WriteNumber("warnings", files.Sum(f => f.Result?.Warnings.Count ?? 0));
                w.WriteNumber("losses", files.Sum(f => f.Result?.Losses.Count ?? 0));
                w.WriteNumber("exitCode", exit);
                w.WriteEndObject();
                w.WriteStartArray("files");
                foreach (FileOutcome f in files) WriteFile(w, f, o);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            ms.WriteByte((byte)'\n');
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(full, ms.ToArray());
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine("E-OUT-IO: report not written: " + ex.Message);
            return 5;
        }
    }

    private static void WriteFile(Utf8JsonWriter w, FileOutcome f, CliOptions o)
    {
        w.WriteStartObject();
        w.WriteString("input", f.Input);
        w.WriteString("inputSha256", f.InputSha);
        w.WriteString("direction", f.Direction == ConvertDirection.TurToOt ? "turtheme->otheme" : "otheme->turtheme");
        w.WriteString("output", f.Output);
        w.WriteString("outputSha256", f.OutputSha);
        w.WriteString("status", f.Status);
        ConvertResult? r = f.Result;
        bool good = (f.Status is "ok" or "warn") && r is not null;
        if (good) w.WriteString("sourceVersion", r!.SourceVersion ?? (f.Direction == ConvertDirection.OtToTur ? o.Target : "4.1.1.2"));
        else w.WriteNull("sourceVersion");
        if (f.Direction == ConvertDirection.OtToTur) w.WriteString("targetVersion", o.Target);
        else w.WriteNull("targetVersion");
        if (good)
        {
            w.WriteStartObject("elements");
            w.WriteNumber("in", r!.ElementsIn);
            w.WriteNumber("out", r.ElementsOut);
            w.WriteEndObject();
            w.WriteStartObject("assets");
            w.WriteNumber("extracted", r.AssetsExtracted);
            w.WriteNumber("deduplicated", r.AssetsDeduplicated);
            w.WriteNumber("bytes", r.AssetBytes);
            w.WriteEndObject();
        }
        else
        {
            w.WriteNull("elements");
            w.WriteNull("assets");
        }
        if (f.ErrCode is null) w.WriteNull("error");
        else
        {
            w.WriteStartObject("error");
            w.WriteString("code", f.ErrCode);
            w.WriteString("message", f.ErrMsg);
            w.WriteNull("detail");
            w.WriteEndObject();
        }
        WriteDiags(w, "warnings", f.Result?.Warnings);
        WriteDiags(w, "losses", f.Result?.Losses);
        w.WriteStartArray("infos");
        foreach (var m in (f.Result?.Infos ?? Array.Empty<ConvertMessage>()).OrderBy(x => x.ElementIndex ?? -1).ThenBy(x => x.Code, StringComparer.Ordinal))
            WriteDiag(w, m.Code, m.ElementIndex, m.Message, m.ElementId, m.Property);
        w.WriteEndArray();
        w.WriteNumber("durationMs", f.Ms);
        w.WriteEndObject();
    }

    private static void WriteDiags(Utf8JsonWriter w, string name, IReadOnlyList<ConvertDiagnostic>? list)
    {
        w.WriteStartArray(name);
        foreach (var d in (list ?? Array.Empty<ConvertDiagnostic>()).OrderBy(x => x.ElementIndex ?? -1).ThenBy(x => x.Code, StringComparer.Ordinal))
            WriteDiag(w, d.Code, d.ElementIndex, d.Message, d.ElementId, d.Property);
        w.WriteEndArray();
    }

    private static void WriteDiag(Utf8JsonWriter w, string code, int? index, string message, string? id, string? prop)
    {
        w.WriteStartObject();
        w.WriteString("code", code);
        if (index is int i) w.WriteNumber("elementIndex", i);
        else w.WriteNull("elementIndex");
        w.WriteString("elementId", id);
        w.WriteString("property", prop);
        w.WriteString("message", message);
        w.WriteEndObject();
    }
}

/// <summary>Test-only fault injection (S05 sec 8 C28 exit 70, C31 atomic write). Null in production.</summary>
internal static class OtconvTestHooks
{
    /// <summary>Invoked with the temp output path after it is flushed and before the rename into place. Throwing simulates a write failure.</summary>
    public static Action<string>? BeforeRename { get; set; }
}
