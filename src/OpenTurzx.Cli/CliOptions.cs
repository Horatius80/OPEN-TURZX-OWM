// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Cli;

/// <summary>Parsed otconv command line (S05 sec 1.2).</summary>
internal sealed class CliOptions
{
    public string? Input { get; private set; }
    public string? Output { get; private set; }
    public string? To { get; private set; }
    public string Target { get; private set; } = "4.1.1.2";
    public bool Batch { get; private set; }
    public bool Recursive { get; private set; }
    public string? OutDir { get; private set; }
    public bool Overwrite { get; private set; }
    public bool DryRun { get; private set; }
    public string? Report { get; private set; }
    public bool Strict { get; private set; }
    public bool Lenient { get; private set; }
    public bool NoLegacy { get; private set; }
    public bool BundleVideo { get; private set; }
    public string? VideoDir { get; private set; }
    public bool Quiet { get; private set; }

    /// <summary>Returns null when valid, otherwise the usage error text (exit 1).</summary>
    public static string? TryParse(string[] args, out CliOptions o)
    {
        o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-o":
                case "--to":
                case "--target":
                case "--out-dir":
                case "--report":
                case "--video-dir":
                    if (i + 1 >= args.Length) return "option " + a + " needs a value";
                    string v = args[++i];
                    switch (a)
                    {
                        case "-o": o.Output = v; break;
                        case "--to": o.To = v.ToLowerInvariant(); break;
                        case "--target": o.Target = v; break;
                        case "--out-dir": o.OutDir = v; break;
                        case "--report": o.Report = v; break;
                        default: o.VideoDir = v; break;
                    }
                    break;
                case "--batch": o.Batch = true; break;
                case "--recursive": o.Recursive = true; break;
                case "--overwrite": o.Overwrite = true; break;
                case "--dry-run": o.DryRun = true; break;
                case "--strict": o.Strict = true; break;
                case "--lenient": o.Lenient = true; break;
                case "--no-legacy": o.NoLegacy = true; break;
                case "--bundle-video": o.BundleVideo = true; break;
                case "--quiet": o.Quiet = true; break;
                default:
                    if (a.Length > 1 && a[0] == '-') return "unknown option " + a;
                    if (o.Input is not null) return "more than one input given";
                    o.Input = a;
                    break;
            }
        }
        if (o.Input is null) return "missing input";
        if (o.To is not null && o.To != "otheme" && o.To != "turtheme") return "--to must be otheme or turtheme";
        if (o.Target is not ("4.1.1.2" or "3.1.1.0" or "source")) return "--target must be 4.1.1.2, 3.1.1.0 or source";
        if (o.Batch && o.Output is not null) return "-o cannot be used with --batch";
        if (o.Recursive && !o.Batch) return "--recursive needs --batch";
        return null;
    }
}
