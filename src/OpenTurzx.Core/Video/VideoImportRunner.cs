// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OpenTurzx.Core.Video;

public sealed record VideoToolOutput(int ExitCode, string StdOut, string StdErr);

public interface IVideoToolHost
{
    IProgress<double>? Progress { get; set; }
    VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout);
    bool FileExists(string path);
    void DeleteFile(string path);
}

public enum VideoImportRunError
{
    None, InvalidArgument, NotVideo, InvalidName, FfmpegNotFound, FfprobeNotFound,
    ConvertFailed, ProcessError, ResultProbeFailed, ResolutionMismatch, StillFailed, CropOutside, UnsupportedImageFormat
}

public sealed record VideoImportRunResult(bool Success, VideoImportKind Kind, VideoImportRunError Error, string? TargetFileName,
    string? FinalPath, int? SourceWidth, int? SourceHeight, int? ResultWidth, int? ResultHeight, string? Detail, bool CleanupFailed);

public sealed record VideoStillResult(bool Success, VideoImportRunError Error, string? OutputPath, string? Detail);

public sealed class VideoImportRunner
{
    public const int ProbeTimeoutSeconds = 15;

    private const string FfmpegName = "ffmpeg.exe";
    private const string FfprobeName = "ffprobe.exe";

    private readonly IVideoToolHost _host;
    private readonly string _appDirectory;
    private readonly string? _pathEnvironment;

    public VideoImportRunner(IVideoToolHost host, string appDirectory, string? pathEnvironment)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _appDirectory = appDirectory ?? throw new ArgumentNullException(nameof(appDirectory));
        _pathEnvironment = pathEnvironment;
    }

    /// <summary>Preferred directory first, then the app directory, then each PATH directory in order; first existing file wins. A host failure while checking means not found.</summary>
    public string? LocateTool(string fileName, string? preferredDirectory = null)
    {
        try
        {
            return Locate(fileName, preferredDirectory);
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            return null;
        }
    }

    /// <summary>Static first-frame args (no seek, T440); the output path is followed by "-y" like the convert call.</summary>
    public static IReadOnlyList<string> StillArgs(string videoPath, string outputPngPath)
        => new[] { "-i", videoPath, "-frames:v", "1", "-an", outputPngPath, "-y" };

    public static IReadOnlyList<string> ImageResizeArgs(string inputPath, string outputPath, int targetWidth, int targetHeight, bool keepAspect)
    {
        var size = string.Create(CultureInfo.InvariantCulture, $"{targetWidth}:{targetHeight}");
        var scale = "scale=" + size + (keepAspect ? ":force_original_aspect_ratio=decrease" : "") + ":flags=lanczos";
        // Composited over black: letterbox bars and transparency both end up black (the panel has no alpha).
        var filter = string.Create(CultureInfo.InvariantCulture,
            $"color=c=black:s={targetWidth}x{targetHeight}[bg];[0:v]{scale}[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,format=rgb24");
        return new[] { "-i", inputPath, "-filter_complex", filter, "-frames:v", "1", outputPath, "-y" };
    }

    public VideoImportRunResult ImportImage(string sourcePath, int panelWidth, int panelHeight, DateTime now, string outputDirectory, bool keepAspect = true)
    {
        if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(outputDirectory) || panelWidth <= 0 || panelHeight <= 0)
            return Fail(VideoImportKind.NotVideo, VideoImportRunError.InvalidArgument, null, "Invalid argument.");
        if (Path.GetExtension(sourcePath).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
            return Fail(VideoImportKind.NotVideo, VideoImportRunError.UnsupportedImageFormat, null, null);
        var ffmpeg = LocateTool(FfmpegName);
        if (ffmpeg == null) return Fail(VideoImportKind.Convert, VideoImportRunError.FfmpegNotFound, null, null);

        var name = Path.GetFileName(sourcePath) + now.ToString("ddHHmmss", CultureInfo.InvariantCulture) + ".png";
        var output = Path.Combine(outputDirectory, name);
        VideoImportRunError error;
        string? detail;
        try
        {
            var run = _host.Run(ffmpeg, ImageResizeArgs(sourcePath, output, panelWidth, panelHeight, keepAspect), TimeSpan.FromSeconds(ProbeTimeoutSeconds));
            if (run.ExitCode == 0 && _host.FileExists(output))
                return new VideoImportRunResult(true, VideoImportKind.Convert, VideoImportRunError.None, name, output, null, null, panelWidth, panelHeight, null, false);
            (error, detail) = (VideoImportRunError.ConvertFailed, LastLine(run.StdErr));
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            (error, detail) = (VideoImportRunError.ProcessError, ex.Message);
        }
        DeleteQuietly(output);
        return Fail(VideoImportKind.Convert, error, null, detail);
    }

    public VideoStillResult ExtractStill(string videoPath, string outputPngPath)
    {
        if (string.IsNullOrEmpty(videoPath) || string.IsNullOrEmpty(outputPngPath))
            return new VideoStillResult(false, VideoImportRunError.InvalidArgument, null, null);
        var ffmpeg = LocateTool(FfmpegName);
        if (ffmpeg == null) return new VideoStillResult(false, VideoImportRunError.FfmpegNotFound, null, null);
        try
        {
            var run = _host.Run(ffmpeg, StillArgs(videoPath, outputPngPath), TimeSpan.FromSeconds(ProbeTimeoutSeconds));
            if (run.ExitCode == 0 && _host.FileExists(outputPngPath))
                return new VideoStillResult(true, VideoImportRunError.None, outputPngPath, null);
            DeleteQuietly(outputPngPath);
            return new VideoStillResult(false, VideoImportRunError.StillFailed, null, LastLine(run.StdErr));
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            DeleteQuietly(outputPngPath);
            return new VideoStillResult(false, VideoImportRunError.ProcessError, null, ex.Message);
        }
    }

    private void DeleteQuietly(string path)
    {
        try
        {
            _host.DeleteFile(path);
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            // Best effort cleanup; the failure result is what the caller needs.
        }
    }

    private string? Locate(string fileName, string? preferredDirectory)
    {
        foreach (var dir in CandidateDirectories(preferredDirectory))
        {
            var candidate = Path.Combine(dir, fileName);
            if (_host.FileExists(candidate)) return candidate;
        }
        return null;
    }

    public static IReadOnlyList<string> ProbeArgs(string path) => new[]
    {
        "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=s=x:p=0", path
    };

    public static bool TryParseSize(string? stdout, out int width, out int height)
    {
        width = 0; height = 0;
        if (stdout == null) return false;
        var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        if (line == null) return false;
        var parts = line.Split('x');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var w) || w <= 0) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h <= 0) return false;
        width = w; height = h;
        return true;
    }

    public VideoImportRunResult Import(string sourcePath, int panelWidth, int panelHeight, DateTime now, string outputDirectory, VideoTransform? transform = null)
    {
        if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(outputDirectory) || panelWidth <= 0 || panelHeight <= 0)
            return Fail(VideoImportKind.NotVideo, VideoImportRunError.InvalidArgument, null, "Invalid argument.");
        try
        {
            return ImportCore(sourcePath, panelWidth, panelHeight, now, outputDirectory, transform);
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            return Fail(VideoImportKind.Convert, VideoImportRunError.ProcessError, null, ex.Message);
        }
    }

    private VideoImportRunResult ImportCore(string sourcePath, int panelWidth, int panelHeight, DateTime now, string outputDirectory, VideoTransform? transform)
    {
        var pre = VideoImportPlanner.Plan(sourcePath, 0, 0, panelWidth, panelHeight, now, outputDirectory, transform);
        if (pre.Kind == VideoImportKind.NotVideo) return Fail(pre.Kind, VideoImportRunError.NotVideo, null, null);
        if (pre.Kind == VideoImportKind.InvalidName) return Fail(pre.Kind, VideoImportRunError.InvalidName, null, null);
        if (pre.Kind == VideoImportKind.CropOutside) return Fail(pre.Kind, VideoImportRunError.CropOutside, null, null);

        var ffmpeg = Locate(FfmpegName, null);
        if (ffmpeg == null) return Fail(pre.Kind, VideoImportRunError.FfmpegNotFound, null, null);
        var ffprobe = Locate(FfprobeName, Path.GetDirectoryName(ffmpeg));
        if (ffprobe == null) return Fail(pre.Kind, VideoImportRunError.FfprobeNotFound, null, null);

        var (sw, sh) = Probe(ffprobe, sourcePath);
        var plan = VideoImportPlanner.Plan(sourcePath, sw, sh, panelWidth, panelHeight, now, outputDirectory, transform);
        if (plan.Kind == VideoImportKind.UseInPlace)
            return new VideoImportRunResult(true, plan.Kind, VideoImportRunError.None, plan.TargetFileName, sourcePath, sw, sh, null, null, null, false);

        var output = plan.OutputPath!;
        VideoToolOutput convert;
        try
        {
            convert = _host.Run(ffmpeg, plan.FfmpegArgs, null);
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            return Failed(plan, VideoImportRunError.ProcessError, sw, sh, null, null, ex.Message, output);
        }
        if (convert.ExitCode != 0)
            return Failed(plan, VideoImportRunError.ConvertFailed, sw, sh, null, null, LastLine(convert.StdErr), output);

        var (rw, rh) = Probe(ffprobe, output);
        if (rw == 0 || rh == 0)
            return Failed(plan, VideoImportRunError.ResultProbeFailed, sw, sh, null, null, null, output);
        if (rw != panelWidth || rh != panelHeight)
            return Failed(plan, VideoImportRunError.ResolutionMismatch, sw, sh, rw, rh, $"{rw}x{rh}", output);
        return new VideoImportRunResult(true, plan.Kind, VideoImportRunError.None, plan.TargetFileName, output, sw, sh, rw, rh, null, false);
    }

    private (int Width, int Height) Probe(string ffprobe, string path)
    {
        try
        {
            var o = _host.Run(ffprobe, ProbeArgs(path), TimeSpan.FromSeconds(ProbeTimeoutSeconds));
            if (o.ExitCode == 0 && TryParseSize(o.StdOut, out var w, out var h)) return (w, h);
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            // Unknown size is not an error (S39 1.1 d); the caller treats 0x0 as unknown.
        }
        return (0, 0);
    }

    private VideoImportRunResult Failed(VideoImportPlan plan, VideoImportRunError error, int sw, int sh, int? rw, int? rh, string? detail, string output)
    {
        var cleanupFailed = false;
        try
        {
            _host.DeleteFile(output);
        }
        catch (Exception ex) when (IsHostFailure(ex))
        {
            cleanupFailed = true;
        }
        return new VideoImportRunResult(false, plan.Kind, error, plan.TargetFileName, null, sw, sh, rw, rh, detail, cleanupFailed);
    }

    private static VideoImportRunResult Fail(VideoImportKind kind, VideoImportRunError error, string? target, string? detail)
        => new(false, kind, error, target, null, null, null, null, null, detail, false);

    private IEnumerable<string> CandidateDirectories(string? preferredDirectory)
    {
        if (!string.IsNullOrEmpty(preferredDirectory)) yield return preferredDirectory;
        if (!string.IsNullOrEmpty(_appDirectory)) yield return _appDirectory;
        if (string.IsNullOrEmpty(_pathEnvironment)) yield break;
        foreach (var raw in _pathEnvironment.Split(Path.PathSeparator))
        {
            var dir = raw.Trim().Trim('"').Trim();
            if (dir.Length > 0) yield return dir;
        }
    }

    private static string? LastLine(string? text)
        => text?.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);

    private static bool IsHostFailure(Exception ex)
        => ex is IOException or TimeoutException or Win32Exception or InvalidOperationException or UnauthorizedAccessException;
}
