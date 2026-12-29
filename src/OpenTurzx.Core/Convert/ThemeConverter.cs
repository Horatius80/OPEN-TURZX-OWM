// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Core.Conversion;

// S05 sec 1.1 library contract. Mappers: TurToOtMapper / OtToTurMapper (ThemeMappers.cs).

/// <summary>Conversion direction (sec 1.2: inferred from extension).</summary>
public enum ConvertDirection
{
    TurToOt,
    OtToTur,
}

/// <summary>File status (sec 1.1 "status"; sec 6.1 exit mapping).</summary>
public enum ConvertStatus
{
    Ok,
    Warn,
    Failed,
    FailedStrict,
}

/// <summary>One report entry: warning (sec 6.3), loss (sec 6.3) or error (sec 6.2).</summary>
public sealed record ConvertDiagnostic(string Code, string Message, int? ElementIndex = null, string? ElementId = null, string? Property = null);

/// <summary>Options of the library call (sec 1.2 flags that affect conversion).</summary>
public sealed class ConvertOptions
{
    /// <summary>ot -> tur target version: "4.1.1.2" (default), "3.1.1.0" or "source" (sec 1.2).</summary>
    public string Target { get; init; } = "4.1.1.2";
    /// <summary>--lenient (sec 1.2, 4.4).</summary>
    public bool Lenient { get; init; }
    /// <summary>--no-legacy (sec 1.2, 3).</summary>
    public bool NoLegacy { get; init; }
    /// <summary>--bundle-video (sec 4.5): signature stub, no logic yet.</summary>
    public bool BundleVideo { get; init; }
    /// <summary>--strict (sec 6.1): any warning or loss fails the file (status FailedStrict, no output).</summary>
    public bool Strict { get; init; }
    /// <summary>Folder that relative video paths resolve against (sec 4.5). Stub: not read yet.</summary>
    public string? InputDirectory { get; init; }
    /// <summary>ot -> tur --video-dir (sec 2.5, 4.5). Stub: not written yet.</summary>
    public string? VideoDirectory { get; init; }
}

/// <summary>Result of one conversion (sec 1.1: outputBytes + report).</summary>
public sealed class ConvertResult
{
    public ConvertStatus Status { get; init; }
    /// <summary>.otheme zip bytes (tur -> ot) or .turtheme NRBF bytes (ot -> tur); null when failed.</summary>
    public byte[]? OutputBytes { get; init; }
    public IReadOnlyList<ConvertDiagnostic> Warnings { get; init; } = Array.Empty<ConvertDiagnostic>();
    /// <summary>Data present in the input that the output cannot hold (sec 6.3 W-LOSS-*).</summary>
    public IReadOnlyList<ConvertDiagnostic> Losses { get; init; } = Array.Empty<ConvertDiagnostic>();
    /// <summary>Failure entries (sec 6.2); empty when converted.</summary>
    public IReadOnlyList<ConvertDiagnostic> Errors { get; init; } = Array.Empty<ConvertDiagnostic>();
    /// <summary>Informational entries (sec 6.3 I-*): never a warning, never fails --strict.</summary>
    public IReadOnlyList<ConvertMessage> Infos { get; init; } = Array.Empty<ConvertMessage>();
    /// <summary>Version of the tur side (input for tur -> ot); null when unknown.</summary>
    public string? SourceVersion { get; init; }
    public int ElementsIn { get; init; }
    public int ElementsOut { get; init; }
    public int AssetsExtracted { get; init; }
    public int AssetsDeduplicated { get; init; }
    public long AssetBytes { get; init; }
}

/// <summary>One informational message (sec 6.3 I-RENDER-DIFF).</summary>
public sealed record ConvertMessage(string Code, string Message, int? ElementIndex = null, string? ElementId = null, string? Property = null);

/// <summary>Pure converter (sec 1.1). Never throws for bad input; failures come back as status failed.</summary>
public static class ThemeConverter
{
    public static ConvertResult Convert(byte[] inputBytes, ConvertDirection direction, ConvertOptions? options = null)
    {
        options ??= new ConvertOptions();
        var ctx = new ConvertContext(options);
        byte[]? output = null;
        try
        {
            if (inputBytes is null) ctx.Fail("E-INPUT", "input is null");
            else if (direction == ConvertDirection.TurToOt) output = TurToOtMapper.Run(inputBytes, ctx);
            else output = OtToTurMapper.Run(inputBytes, ctx);
        }
        catch (Exception ex)
        {
            ctx.Fail("E-INTERNAL", ex.GetType().Name + ": " + ex.Message);
        }

        if (ctx.Errors.Count > 0)
            return Build(ConvertStatus.Failed, null, ctx);
        bool dirty = ctx.Warnings.Count > 0 || ctx.Losses.Count > 0;
        if (dirty && options.Strict)
            return Build(ConvertStatus.FailedStrict, null, ctx);
        return Build(dirty ? ConvertStatus.Warn : ConvertStatus.Ok, output, ctx);
    }

    private static ConvertResult Build(ConvertStatus status, byte[]? bytes, ConvertContext ctx) => new()
    {
        Status = status,
        OutputBytes = bytes,
        Warnings = ctx.Warnings,
        Losses = ctx.Losses,
        Errors = ctx.Errors,
        Infos = ctx.Infos,
        SourceVersion = ctx.SourceVersion,
        ElementsIn = ctx.ElementsIn,
        ElementsOut = ctx.ElementsOut,
        AssetsExtracted = ctx.AssetsExtracted,
        AssetsDeduplicated = ctx.AssetsDeduplicated,
        AssetBytes = ctx.AssetBytes,
    };
}

/// <summary>Collects diagnostics of one conversion. W-LOSS-* codes go to Losses, other W-* to Warnings (sec 6.3).</summary>
internal sealed class ConvertContext
{
    public ConvertContext(ConvertOptions options) { Options = options; Current = this; }
    /// <summary>Sink for diagnostics raised by static helpers (colour resolution); the latest context of the thread.</summary>
    [ThreadStatic] public static ConvertContext? Current;
    public ConvertOptions Options { get; }
    /// <summary>Version of the tur input (tur -> ot only); null when unknown.</summary>
    public string? SourceVersion { get; set; }
    /// <summary>True once the first video element was mapped (tur -> ot; one video per theme).</summary>
    public bool VideoSeen { get; set; }
    /// <summary>True when the tur source predates the alpha members (everything but 4.1.1.2).</summary>
    public bool AlphaAbsent => SourceVersion is not null && SourceVersion != "4.1.1.2";
    public int ElementsIn { get; set; }
    public int ElementsOut { get; set; }
    public int AssetRefs { get; set; }
    public int AssetsExtracted { get; set; }
    public int AssetsDeduplicated { get; set; }
    public long AssetBytes { get; set; }
    private static string? IdOf(int? index) => index is int i ? "e" + (i + 1).ToString("D3", System.Globalization.CultureInfo.InvariantCulture) : null;
    public List<ConvertDiagnostic> Warnings { get; } = new();
    public List<ConvertDiagnostic> Losses { get; } = new();
    public List<ConvertDiagnostic> Errors { get; } = new();
    public List<ConvertMessage> Infos { get; } = new();

    public void Info(string code, string message, int? index = null, string? property = null) => Infos.Add(new ConvertMessage(code, message, index, IdOf(index), property));

    public void Warn(string code, string message, int? index = null, string? property = null)
    {
        var d = new ConvertDiagnostic(code, message, index, IdOf(index), property);
        if (code.StartsWith("W-LOSS", StringComparison.Ordinal)) Losses.Add(d);
        else Warnings.Add(d);
    }

    public void Fail(string code, string message) => Errors.Add(new ConvertDiagnostic(code, message));
}
