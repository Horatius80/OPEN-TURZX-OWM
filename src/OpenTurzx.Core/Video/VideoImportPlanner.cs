// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Video;

public enum VideoImportKind { NotVideo, InvalidName, UseInPlace, Convert, CropOutside }

public sealed record VideoImportPlan(VideoImportKind Kind, string? TargetFileName, string? OutputPath, IReadOnlyList<string> FfmpegArgs);

/// <summary>
/// Optional video transform: clockwise quarter turns, then the rectangle in panel pixels where the
/// rotated source frame is drawn. A null placement stretches the whole frame to the panel.
/// </summary>
public sealed record VideoTransform(int QuarterTurns = 0, System.Drawing.Rectangle? Placement = null)
{
    public bool IsIdentity(int panelWidth, int panelHeight)
        => QuarterTurns % 4 == 0 && (Placement is not { } r || r == new System.Drawing.Rectangle(0, 0, panelWidth, panelHeight));

    public bool Covers(int panelWidth, int panelHeight)
        => Placement is not { } r
            || (r.X <= 0 && r.Y <= 0 && (long)r.X + r.Width >= panelWidth && (long)r.Y + r.Height >= panelHeight);
}

public static class VideoImportPlanner
{
    private static readonly Regex NameRule = new("^[A-Za-z0-9_.-]+$", RegexOptions.Compiled);

    /// <summary>
    /// Plans a video import (S39 1.1-1.3). Pure: no IO, no clock read.
    /// Throws ArgumentException for an empty source path or output directory and
    /// ArgumentOutOfRangeException for a non-positive panel size.
    /// </summary>
    public static VideoImportPlan Plan(string sourcePath, int sourceWidth, int sourceHeight, int panelWidth, int panelHeight, DateTime now, string outputDirectory, VideoTransform? transform = null)
    {
        if (string.IsNullOrEmpty(sourcePath)) throw new ArgumentException("Source path is required.", nameof(sourcePath));
        if (string.IsNullOrEmpty(outputDirectory)) throw new ArgumentException("Output directory is required.", nameof(outputDirectory));
        if (panelWidth <= 0) throw new ArgumentOutOfRangeException(nameof(panelWidth));
        if (panelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(panelHeight));

        var picked = Path.GetFileName(sourcePath);
        var lastPart = picked.Substring(picked.LastIndexOf('.') + 1).ToLowerInvariant();
        var isMp4 = lastPart.Contains("mp4");
        var isGif = !isMp4 && lastPart.Contains("gif");
        if (!isMp4 && !isGif) return Empty(VideoImportKind.NotVideo);
        if (!NameRule.IsMatch(picked)) return Empty(VideoImportKind.InvalidName);
        if (transform != null && !transform.Covers(panelWidth, panelHeight)) return Empty(VideoImportKind.CropOutside);

        var transformed = transform != null && !transform.IsIdentity(panelWidth, panelHeight);
        if (!transformed && isMp4 && sourceWidth == panelWidth && sourceHeight == panelHeight && sourceWidth > 0 && sourceHeight > 0)
            return new VideoImportPlan(VideoImportKind.UseInPlace, picked, null, Array.Empty<string>());

        var target = picked + now.ToString("ddhhmmss", CultureInfo.InvariantCulture) + ".mp4";
        var output = Path.Combine(outputDirectory, target);
        var filters = new List<string>();
        switch ((((transform?.QuarterTurns ?? 0) % 4) + 4) % 4)
        {
            case 1: filters.Add("transpose=1"); break;
            case 2: filters.Add("transpose=1,transpose=1"); break;
            case 3: filters.Add("transpose=2"); break;
        }
        // Crop in ffmpeg iw/ih expressions (after rotate), so no probed source size is needed.
        if (transform?.Placement is { } r && r != new System.Drawing.Rectangle(0, 0, panelWidth, panelHeight))
            filters.Add($"crop=iw*{panelWidth}/{r.Width}:ih*{panelHeight}/{r.Height}:iw*{-(long)r.X}/{r.Width}:ih*{-(long)r.Y}/{r.Height}");
        filters.Add($"scale={panelWidth}:{panelHeight},setsar=1:1");
        var args = new List<string>
        {
            "-i", sourcePath, "-vf", string.Join(",", filters), "-c:v", "libx264", "-crf", "20"
        };
        if (isGif) { args.Add("-r"); args.Add("24"); }
        args.Add("-an");
        if (isGif) { args.Add("-pix_fmt"); args.Add("yuv420p"); }
        args.AddRange(new[] { "-f", "mp4", output, "-y" });
        return new VideoImportPlan(VideoImportKind.Convert, target, output, args);
    }

    private static VideoImportPlan Empty(VideoImportKind kind) => new(kind, null, null, Array.Empty<string>());
}
