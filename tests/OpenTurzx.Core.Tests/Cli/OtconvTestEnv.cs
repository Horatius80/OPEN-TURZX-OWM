// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Security.Cryptography;
using System.Text.Json;
using OpenTurzx.Cli;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;

namespace OpenTurzx.Core.Tests.Cli;

/// <summary>Per-test temp folder under Path.GetTempPath()/otconv-tests/guid; deleted in Dispose.</summary>
public sealed class OtconvTempDir : IDisposable
{
    public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "otconv-tests", Guid.NewGuid().ToString("N"));

    public OtconvTempDir() => Directory.CreateDirectory(Root);

    public string Under(string relative)
    {
        string full = System.IO.Path.Combine(Root, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        return full;
    }

    public string WriteFile(string relative, byte[] bytes)
    {
        string full = Under(relative);
        File.WriteAllBytes(full, bytes);
        return full;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Fixture builders and in-process CLI runner for the otconv tests (S05 sec 8).</summary>
public static class OtconvTestEnv
{
    public static byte[] MinimalTurtheme(string name, params TurthemeItem[] items)
    {
        var theme = new TurthemeTheme(name, 960, 320, false, 24, items);
        using var ms = new MemoryStream();
        TurthemeWriter.Write(theme, ms);
        return ms.ToArray();
    }

    public static byte[] MinimalOpenTheme(string name)
    {
        var doc = new OpenThemeDocument { Name = name, Canvas = new OpenCanvas { Width = 960, Height = 320 } };
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    public static byte[] JunkBytes() => new byte[] { 0x00, 0x01, 0x02, 0x03, 0xFF };

    /// <summary>Runs otconv in-process through OtconvApp.Run (no child process).</summary>
    public static (int Exit, string Stdout, string Stderr) Run(params string[] args)
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        int code = OtconvApp.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    public static string Sha256(string file) =>
        System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

    public static JsonDocument ReadReport(string file) => JsonDocument.Parse(File.ReadAllBytes(file));
}
