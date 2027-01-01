// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Shell;

// S08 sec 6.1.
public static class NetworkPolicy
{
    public const string WeatherHost = "api.openweathermap.org";
    public const string UpdateHost = "api.github.com";

    // T381 (D12, USER 2026-12-13): vendor theme-pack download host; browser link only, never an app network call.
    public const string VendorThemeHost = "www.turzx.com";

    // S40: pinned look-alike font download host.
    public const string FontHost = "raw.githubusercontent.com";

    // Update files start at the release download path of this host and may be redirected once to the asset host.
    // Only the update download client may contact these two hosts.
    public const string DownloadHost = "github.com";
    public const string ReleaseAssetHost = "release-assets.githubusercontent.com";
    public const string ReleaseDownloadPath = "/Horatius80/Open-TURZX-OWM/releases/download/";

    // Allowlisted outbound hosts (sec 6.1, S40).
    public static IReadOnlyList<string> AllowedHosts { get; } = new[] { WeatherHost, UpdateHost, FontHost };

    // About-page browser links (sec 6.1): user-click only, not an app network call (CEO ruling).
    public static IReadOnlyList<string> AboutLinkHosts { get; } = new[] { "github.com", "openweathermap.org", VendorThemeHost, "pawnio.eu" }; // openweathermap.org: user-facing OpenWeather free-key link (CEO decision D4, 2026-12-03); VendorThemeHost: vendor theme-pack download link (T381, USER 2026-12-13); pawnio.eu: official PawnIO link (T944, T991)

    // The only factory allowed to construct HttpClient (sec 7 A25). Transport is wrapped by the guard handler.
    public static HttpClient CreateClient(HttpMessageHandler transport, Version appVersion, bool updateChecksEnabled, bool disposeTransport = true)
    {
        var guard = new NetworkGuardHandler(transport, updateChecksEnabled, disposeTransport);
        var client = new HttpClient(guard, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTURZX/" + (appVersion ?? new Version(1, 0, 0)).ToString(3));
        return client;
    }

    // Client for update files only. It has no total timeout, so the caller must end a stalled download.
    public static HttpClient CreateUpdateDownloadClient(HttpMessageHandler transport, Version appVersion, bool disposeTransport = true)
    {
        var guard = new UpdateDownloadGuardHandler(transport, disposeTransport);
        var client = new HttpClient(guard, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenTURZX/" + (appVersion ?? new Version(1, 0, 0)).ToString(3));
        return client;
    }

    // Real transport: no automatic redirects, no cookies (the guard follows redirects itself).
    public static HttpMessageHandler CreateDefaultTransport() =>
        new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };

    public static Version CurrentVersion() =>
        typeof(NetworkPolicy).Assembly.GetName().Version ?? new Version(1, 0, 0);
}

// Guard: https only, allowlisted hosts only, same-host redirects only, api.github.com refused unless updates on.
public sealed class NetworkGuardHandler : DelegatingHandler
{
    private const int MaxHops = 5;
    private readonly bool _updates;
    private readonly bool _disposeInner;

    public NetworkGuardHandler(HttpMessageHandler inner, bool updateChecksEnabled) : this(inner, updateChecksEnabled, true) { }

    public NetworkGuardHandler(HttpMessageHandler inner, bool updateChecksEnabled, bool disposeInner) : base(inner)
    {
        _updates = updateChecksEnabled;
        _disposeInner = disposeInner;
    }

    protected override void Dispose(bool disposing) => base.Dispose(disposing && _disposeInner);

    private void Check(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
            throw new HttpRequestException("Request refused: https required.");
        string host = uri.Host;
        if (!NetworkPolicy.AllowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase)
            || (string.Equals(host, NetworkPolicy.UpdateHost, StringComparison.OrdinalIgnoreCase) && !_updates))
            throw new HttpRequestException("Request refused: host not allowed.");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Check(request.RequestUri);
        Uri origin = request.RequestUri!;
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        for (int hop = 0; IsRedirect(response.StatusCode) && response.Headers.Location is { } loc; hop++)
        {
            Uri target = loc.IsAbsoluteUri ? loc : new Uri(origin, loc);
            response.Dispose();
            if (hop >= MaxHops) throw new HttpRequestException("Request refused: too many redirects.");
            Check(target);
            if (!string.Equals(target.Host, origin.Host, StringComparison.OrdinalIgnoreCase))
                throw new HttpRequestException("Request refused: cross-host redirect.");
            using var next = new HttpRequestMessage(HttpMethod.Get, target);
            foreach (var h in request.Headers) next.Headers.TryAddWithoutValidation(h.Key, h.Value);
            response = await base.SendAsync(next, cancellationToken).ConfigureAwait(false);
            origin = target;
        }
        return response;
    }

    internal static bool IsRedirect(HttpStatusCode c) =>
        c is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}

// Guard for update files: https only, starts at the release download path, follows one redirect to the asset host.
internal sealed class UpdateDownloadGuardHandler : DelegatingHandler
{
    private readonly bool _disposeInner;

    public UpdateDownloadGuardHandler(HttpMessageHandler inner, bool disposeInner) : base(inner) => _disposeInner = disposeInner;

    protected override void Dispose(bool disposing) => base.Dispose(disposing && _disposeInner);

    // The inherited synchronous path would reach the transport without any address check.
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Update downloads are asynchronous only.");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri start = CheckAddress(request.RequestUri, NetworkPolicy.DownloadHost);
        // Uri resolves dot segments itself but keeps escaped separators, so any escape in the path is refused.
        if (!start.AbsolutePath.StartsWith(NetworkPolicy.ReleaseDownloadPath, StringComparison.OrdinalIgnoreCase)
            || start.AbsolutePath.Contains('%'))
            throw new HttpRequestException("Request refused: not a release download path.");

        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!IsRedirectWithTarget(response)) return response;

        Uri.TryCreate(start, response.Headers.Location, out Uri? location);
        response.Dispose();
        Uri target = CheckAddress(location, NetworkPolicy.ReleaseAssetHost);

        // Credentials and cookies of the first request must not reach the other host.
        using var next = new HttpRequestMessage(HttpMethod.Get, target);
        if (request.Headers.TryGetValues("User-Agent", out var userAgent))
            next.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        response = await base.SendAsync(next, cancellationToken).ConfigureAwait(false);
        if (!IsRedirectWithTarget(response)) return response;

        response.Dispose();
        throw new HttpRequestException("Request refused: too many redirects.");
    }

    private static bool IsRedirectWithTarget(HttpResponseMessage response) =>
        NetworkGuardHandler.IsRedirect(response.StatusCode) && response.Headers.Location is not null;

    private static Uri CheckAddress(Uri? uri, string host)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
            throw new HttpRequestException("Request refused: https required.");
        if (!uri.IsDefaultPort || uri.UserInfo.Length != 0)
            throw new HttpRequestException("Request refused: port or credentials in the address.");
        if (!string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase))
            throw new HttpRequestException("Request refused: host not allowed.");
        return uri;
    }
}
