// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Shell;

public enum UpdateOutcome { Offer, NoOffer, Silent, Throttled }

public sealed record UpdateAsset(string Name, Uri Url, long Size, string? Sha256);

public sealed record UpdateResult(UpdateOutcome Outcome, string? Tag, Uri? ReleasePage, string? Notes,
    UpdateAsset? Package = null, UpdateAsset? Changelog = null);

// Reads release metadata only and never downloads or runs anything. A failed check is reported as Silent.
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

    // The newest version seen by a check, while it is newer than the running one. Reading it sends no request.
    public string? AvailableVersion
    {
        get
        {
            string? text = ReadState().Available;
            return TryParseVersion(text, out Version? v) && v > Normalize(_current) ? VersionText(text!) : null;
        }
    }

    // A skipped version is not offered by automatic checks.
    public void SkipVersion(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!TryParseVersion(version, out Version? skipped)) return;
        State state = ReadState();
        bool isAvailable = TryParseVersion(state.Available, out Version? available) && available == skipped;
        WriteState(state with { Skipped = VersionText(version), Available = isAvailable ? null : state.Available });
    }

    public async Task<UpdateResult> CheckAsync(bool automatic, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _clock();
        State before = ReadState();
        if (automatic && DateTimeOffset.TryParse(before.LastCheckUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset last)
            && now - last < TimeSpan.FromHours(24))
            return new UpdateResult(UpdateOutcome.Throttled, null, null, null);
        WriteState(before with { LastCheckUtc = now.UtcDateTime.ToString("o", CultureInfo.InvariantCulture) });
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            using HttpResponseMessage resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return Silent();
            string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            string? tag = Str(root, "tag_name");
            if (tag is null || !TryParseVersion(tag, out Version? latest)) return Silent();
            // Read again: the state may have changed while the request was running.
            State state = ReadState();
            if (latest <= Normalize(_current))
            {
                WriteState(state with { Available = null });
                return new UpdateResult(UpdateOutcome.NoOffer, tag, null, null);
            }
            if (automatic && TryParseVersion(state.Skipped, out Version? skipped) && skipped == latest)
                return new UpdateResult(UpdateOutcome.NoOffer, tag, null, null);
            string version = VersionText(tag);
            var result = new UpdateResult(UpdateOutcome.Offer, tag, HttpsUri(Str(root, "html_url")), Str(root, "body"),
                Asset(root, $"OpenTURZX-{version}-win-x64.zip"), Asset(root, "CHANGELOG.md"));
            WriteState(state with { Available = version });
            return result;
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

    private static Uri? HttpsUri(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? u) && u.Scheme == Uri.UriSchemeHttps ? u : null;

    private static UpdateAsset? Asset(JsonElement release, string name)
    {
        if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (JsonElement a in assets.EnumerateArray())
        {
            if (!string.Equals(Str(a, "name"), name, StringComparison.Ordinal)) continue;
            if (HttpsUri(Str(a, "browser_download_url")) is { } url
                && a.TryGetProperty("size", out JsonElement s) && s.ValueKind == JsonValueKind.Number
                && s.TryGetInt64(out long size) && size > 0)
                return new UpdateAsset(name, url, size, Sha256(Str(a, "digest")));
        }
        return null;
    }

    private static string? Sha256(string? digest)
    {
        const string Prefix = "sha256:";
        if (digest is null || !digest.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        string hex = digest[Prefix.Length..];
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex.ToLowerInvariant() : null;
    }

    private static Version Normalize(Version v) =>
        new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    // The version as stored and used in asset names: no leading "v" and no "-" or "+" suffix.
    private static string VersionText(string tag)
    {
        string t = tag.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(new[] { '-', '+' });
        return cut >= 0 ? t[..cut] : t;
    }

    private static bool TryParseVersion(string? text, out Version? v)
    {
        if (text is not null && Version.TryParse(VersionText(text), out Version? p)) { v = Normalize(p); return true; }
        v = null;
        return false;
    }

    // A missing or damaged state file counts as empty.
    private State ReadState()
    {
        var empty = new State(null, null, null);
        try
        {
            string path = Path.Combine(_stateDir, StateFile);
            if (!File.Exists(path)) return empty;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            return new State(Str(root, "lastCheckUtc"), Str(root, "availableVersion"), Str(root, "skippedVersion"));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { return empty; }
    }

    private void WriteState(State state)
    {
        bool outdated = TryParseVersion(state.Available, out Version? available) && available <= Normalize(_current);
        try
        {
            Directory.CreateDirectory(_stateDir);
            File.WriteAllText(Path.Combine(_stateDir, StateFile), JsonSerializer.Serialize(new
            {
                lastCheckUtc = state.LastCheckUtc,
                availableVersion = outdated ? null : state.Available,
                skippedVersion = state.Skipped,
            }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private sealed record State(string? LastCheckUtc, string? Available, string? Skipped);
}
