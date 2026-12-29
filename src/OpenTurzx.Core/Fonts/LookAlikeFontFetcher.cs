// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Security.Cryptography;

namespace OpenTurzx.Core.Fonts;

// One downloadable look-alike (S40 sec 3): vendor family, OFL substitute and its pinned upstream file.
public sealed record FontDownloadEntry(
    string Family, string Substitute, string FileName, string Url, string Sha256, string OFLUrl, string Copyright);

// ErrorKey: null on success, else "fonts.err.offline" or "fonts.err.hash".
public sealed record FontDownloadResult(bool Ok, string? ErrorKey, byte[]? Bytes);

// S40 sec 3 and 7. All HTTP goes through the injected handler; the files are never part of the repo.
public sealed class LookAlikeFontFetcher
{
    public const string Commit = "1179807583d55291a13604e30b6affd988d08bb4";
    public const int ConnectTimeoutSeconds = 15;
    public const int ReadTimeoutSeconds = 60;
    public const int MaxRetries = 2;

    private const string Base = "https://raw.githubusercontent.com/google/fonts/" + Commit + "/ofl/";
    private const string BarlowCopyright = "Copyright 2017 The Barlow Project Authors (https://github.com/jpt/barlow)";

    // Keeps one download's sweep from removing another download's temp file.
    private static readonly object FileGate = new();

    private readonly HttpMessageHandler _handler;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _readTimeout;

    public static IReadOnlyList<FontDownloadEntry> Entries { get; } = new[]
    {
        Entry("GeForce", "Barlow Bold", "barlow", "Barlow-Bold.ttf",
            "84e6a4d61e7c3e21f3c50ea6a4f7e5303a3467864c038be6ea3759bab8d547f9", BarlowCopyright),
        Entry("Bahnschrift", "Barlow SemiBold", "barlow", "Barlow-SemiBold.ttf",
            "86577cb32f8abe3673db53ca0f4221e6856751a4f6730c867e00f720f8bb1fc5", BarlowCopyright),
        Entry("RACE SPACE", "Russo One", "russoone", "RussoOne-Regular.ttf",
            "bc0abcc660bd8b7ad3000ecb2898a27c58a29a50f7ec81652fa12e75148d09df",
            "Copyright (c) 2011-2012, Jovanny Lemonad (jovanny.ru), with Reserved Font Name \"Russo\""),
        Entry("Quantum", "Saira Stencil One", "sairastencilone", "SairaStencilOne-Regular.ttf",
            "781496fdaf8e04cf6741b31025f6b4ba84f66021b097a8e0d85cbea2180cf223",
            "Copyright 2019 The Saira Stencil Project Authors (https://github.com/Omnibus-Type/Saira/SairaStencil)"),
    };

    // timeouts replaces both the connect and the read timeout.
    public LookAlikeFontFetcher(HttpMessageHandler handler, TimeSpan? timeouts = null)
    {
        _handler = handler;
        _connectTimeout = timeouts ?? TimeSpan.FromSeconds(ConnectTimeoutSeconds);
        _readTimeout = timeouts ?? TimeSpan.FromSeconds(ReadTimeoutSeconds);
    }

    public static string ComputeSha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // Installs into <fontsRoot>/<Substitute>/. File system errors are thrown; no temp file stays behind.
    public async Task<FontDownloadResult> DownloadAsync(FontDownloadEntry entry, string fontsRoot, CancellationToken ct = default)
    {
        var font = await GetAsync(entry.Url, ct).ConfigureAwait(false);
        if (font is null) return Offline();
        if (ComputeSha256(font) != entry.Sha256) return new FontDownloadResult(false, "fonts.err.hash", null);

        var license = await GetAsync(entry.OFLUrl, ct).ConfigureAwait(false);
        if (license is null) return Offline();

        Install(entry, fontsRoot, font, license);
        return new FontDownloadResult(true, null, font);
    }

    private static FontDownloadEntry Entry(string family, string substitute, string dir, string file, string sha256, string copyright) =>
        new(family, substitute, file, Base + dir + "/" + file, sha256, Base + dir + "/OFL.txt", copyright);

    private static FontDownloadResult Offline() => new(false, "fonts.err.offline", null);

    private static void Install(FontDownloadEntry entry, string fontsRoot, byte[] font, byte[] license)
    {
        lock (FileGate)
        {
            var tempDir = Path.Combine(fontsRoot, ".tmp");
            var targetDir = Path.Combine(fontsRoot, entry.Substitute);
            var tempFont = Path.Combine(tempDir, entry.FileName);
            var tempLicense = Path.Combine(tempDir, "OFL.txt");
            try
            {
                Directory.CreateDirectory(tempDir);
                File.WriteAllBytes(tempFont, font);
                File.WriteAllBytes(tempLicense, license);
                Directory.CreateDirectory(targetDir);
                // License first: the font is never visible without it.
                File.Move(tempLicense, Path.Combine(targetDir, "OFL.txt"), overwrite: true);
                File.Move(tempFont, Path.Combine(targetDir, entry.FileName), overwrite: true);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    // Null = still failing after the retries. Cancellation by the caller is thrown.
    private async Task<byte[]?> GetAsync(string url, CancellationToken ct)
    {
        using var invoker = new HttpMessageInvoker(_handler, disposeHandler: false);
        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                timeout.CancelAfter(_connectTimeout);
                using var response = await invoker.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    System.Diagnostics.Trace.TraceWarning("font download " + url + ": HTTP " + (int)response.StatusCode);
                    continue;
                }

                timeout.CancelAfter(_readTimeout);
                return await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
                && !ct.IsCancellationRequested)
            {
                System.Diagnostics.Trace.TraceWarning("font download " + url + ": " + ex.Message);
            }
        }

        return null;
    }
}
