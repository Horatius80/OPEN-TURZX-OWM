// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Shell;

public enum UpdateDownloadResult { Ok, MissingDigest, WrongDigest, TooLarge, Stalled, Cancelled, Failed }

public readonly record struct UpdateDownloadProgress(long Received, long Total)
{
    public int Percent => Total <= 0 ? 0 : (int)(Received * 100 / Total);
}

// Saves one update file and checks its size and SHA-256. The file stays on disk only when the result is Ok.
public sealed class UpdateDownloader
{
    public const long MaxPackageBytes = 512L * 1024 * 1024;
    public static readonly TimeSpan DefaultDataTimeout = TimeSpan.FromSeconds(30);
    private const int BufferSize = 81920;

    private readonly HttpClient _http;
    private readonly TimeSpan _dataTimeout;
    private readonly long _maxBytes;

    // The caller keeps ownership of the client.
    public UpdateDownloader(HttpClient http, TimeSpan? dataTimeout = null, long maxBytes = MaxPackageBytes)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _dataTimeout = dataTimeout ?? DefaultDataTimeout;
        _maxBytes = maxBytes;
    }

    // Expected failures are returned as a result. An existing target file is never overwritten or deleted.
    public async Task<UpdateDownloadResult> DownloadAsync(UpdateAsset asset, string targetPath,
        IProgress<UpdateDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(targetPath);
        if (cancellationToken.IsCancellationRequested) return UpdateDownloadResult.Cancelled;
        if (string.IsNullOrEmpty(asset.Sha256)) return UpdateDownloadResult.MissingDigest;
        if (asset.Size > _maxBytes) return UpdateDownloadResult.TooLarge;

        // The time limit runs only while waiting for the network, never during disk writes or progress callbacks.
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            wait.CancelAfter(_dataTimeout);
            using HttpResponseMessage response = await _http
                .GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, wait.Token).ConfigureAwait(false);
            wait.CancelAfter(Timeout.InfiniteTimeSpan);
            if (!response.IsSuccessStatusCode) return UpdateDownloadResult.Failed;
            if (response.Content.Headers.ContentLength > asset.Size) return UpdateDownloadResult.TooLarge;

            wait.CancelAfter(_dataTimeout);
            using Stream body = await response.Content.ReadAsStreamAsync(wait.Token).ConfigureAwait(false);
            wait.CancelAfter(Timeout.InfiniteTimeSpan);
            return await SaveAsync(body, asset, targetPath, progress, wait, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            if (cancellationToken.IsCancellationRequested) return UpdateDownloadResult.Cancelled;
            return wait.IsCancellationRequested ? UpdateDownloadResult.Stalled : UpdateDownloadResult.Failed;
        }
    }

    private async Task<UpdateDownloadResult> SaveAsync(Stream body, UpdateAsset asset, string targetPath,
        IProgress<UpdateDownloadProgress>? progress, CancellationTokenSource wait, CancellationToken cancellationToken)
    {
        // Creating the file fails when it already exists, so the cleanup below only ever deletes our own file.
        var file = new FileStream(targetPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize, useAsync: true);
        bool keep = false;
        try
        {
            UpdateDownloadResult result;
            await using (file.ConfigureAwait(false))
            {
                result = await CopyAsync(body, file, asset.Size, progress, wait, cancellationToken).ConfigureAwait(false)
                    ? await CheckDigestAsync(file, asset.Sha256!, cancellationToken).ConfigureAwait(false)
                    : UpdateDownloadResult.TooLarge;
            }
            keep = result == UpdateDownloadResult.Ok;
            return result;
        }
        finally
        {
            if (!keep) Delete(targetPath);
        }
    }

    // Returns false when the body is longer than the announced size. The extra block is not written.
    private async Task<bool> CopyAsync(Stream body, FileStream file, long size,
        IProgress<UpdateDownloadProgress>? progress, CancellationTokenSource wait, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var last = new UpdateDownloadProgress(0, size);
        progress?.Report(last);
        while (true)
        {
            wait.CancelAfter(_dataTimeout);
            int read = await body.ReadAsync(buffer, wait.Token).ConfigureAwait(false);
            wait.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0) return true;
            if (last.Received + read > size) return false;
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

            var now = new UpdateDownloadProgress(last.Received + read, size);
            if (now.Percent != last.Percent) progress?.Report(now);
            last = now;
        }
    }

    // Reads the saved file through the handle that wrote it, so nothing can change the file before the check.
    private static async Task<UpdateDownloadResult> CheckDigestAsync(FileStream file, string expected, CancellationToken cancellationToken)
    {
        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        file.Position = 0;
        byte[] hash = await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false);
        return string.Equals(System.Convert.ToHexString(hash), expected, StringComparison.OrdinalIgnoreCase)
            ? UpdateDownloadResult.Ok
            : UpdateDownloadResult.WrongDigest;
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Update file could not be deleted: " + ex.GetType().Name);
        }
    }
}
