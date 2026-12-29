// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Shell;

public enum UpdateOutcome { Offer, NoOffer, Silent, Throttled }

public sealed record UpdateResult(UpdateOutcome Outcome, string? Tag, Uri? ReleasePage, string? Notes);

// S08 sec 6.2. Metadata only: never downloads or runs anything. Errors are silent.
public sealed class UpdateChecker
{
    // Fixed latest-release URL of the project repository (owner/name to be confirmed by the CEO).
    public const string LatestReleaseUrl = "https://api.github.com/repos/Horatius80/Open-TURZX-OWM/releases/latest";
    private const string StateFile = "update-state.json";

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Version _current;
    private readonly string _stateDir;

    public UpdateChecker(HttpClient http, Func<DateTimeOffset> clock, Version currentVersion, string stateDir)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _current = currentVersion ?? throw new ArgumentNullException(nameof(currentVersion));
        _stateDir = stateDir ?? throw new ArgumentNullException(nameof(stateDir));
    }

    public async Task<UpdateResult> CheckAsync(bool automatic, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _clock();
        if (automatic && LastCheck() is { } last && now - last < TimeSpan.FromHours(24))
            return new UpdateResult(UpdateOutcome.Throttled, null, null, null);
        SaveLastCheck(now);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return Silent();
            string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            string? tag = Str(root, "tag_name");
            if (tag is null || !TryParseTag(tag, out Version? latest)) return Silent();
            if (latest <= Normalize(_current)) return new UpdateResult(UpdateOutcome.NoOffer, tag, null, null);
            Uri? page = Uri.TryCreate(Str(root, "html_url"), UriKind.Absolute, out Uri? u) && u.Scheme == Uri.UriSchemeHttps ? u : null;
            return new UpdateResult(UpdateOutcome.Offer, tag, page, Str(root, "body"));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return Silent();
        }
    }

    private static UpdateResult Silent() => new(UpdateOutcome.Silent, null, null, null);

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static Version Normalize(Version v) => new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    private static bool TryParseTag(string tag, out Version? v)
    {
        string t = tag.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) t = t[..cut];
        if (Version.TryParse(t, out Version? p)) { v = Normalize(p); return true; }
        v = null;
        return false;
    }

    private DateTimeOffset? LastCheck()
    {
        try
        {
            string path = Path.Combine(_stateDir, StateFile);
            if (!File.Exists(path)) return null;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            return DateTimeOffset.TryParse(Str(doc.RootElement, "lastCheckUtc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset d) ? d : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void SaveLastCheck(DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(_stateDir);
            File.WriteAllText(Path.Combine(_stateDir, StateFile),
                JsonSerializer.Serialize(new { lastCheckUtc = now.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
