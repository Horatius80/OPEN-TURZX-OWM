// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 7 A25-A27 (network surface). Headless: recording handler + temp dir, no UI, no input.
public sealed class NetworkPolicyTests : IDisposable
{
    private const string WeatherSentinel = "OTSENT-weather-key-7f3a91";
    private static readonly Version AppVersion = new(1, 0, 0);
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] BannedSubstrings = { "turzx.com", "myqcloud", "qweather", "baidu", "discuz" };
    private static readonly Regex UrlLiteral = new(@"https?://(?<host>[A-Za-z0-9.\-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BareHostLiteral = new(@"""(?<host>[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.(com|org|cn|cc|dev|app))""", RegexOptions.Compiled);
    private static readonly Regex HttpClientCtor = new(@"new\s+HttpClient\s*\(", RegexOptions.Compiled);
    // XML namespace identifier (not a network endpoint): Task Scheduler task schema, used by Autostart.cs.
    // Exempted by exact literal only; every other URL/host literal is still checked.
    private const string TaskSchedulerXmlNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    // XML namespace identifiers (not network endpoints) of the WPF inline XAML template in SysInfoView.xaml.cs.
    // Exempted by the 2 exact literals only; any other schemas.microsoft.com URL is still checked.
    private const string WpfPresentationXmlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string WpfXamlXmlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    // T381: vendor theme-pack download URL (About-page browser link, user-click only; host www.turzx.com is allowlisted).
    // Exempted by the exact literals only from the banned-substring scan; every other turzx.com occurrence is still banned.
    private const string VendorThemePackUrl = "https://www.turzx.com/en/2023/03/02/%E7%9B%B4%E9%93%BE%E4%B8%8B%E8%BD%BDdirectdownload/";
    private const string VendorThemeHost = "www.turzx.com";
    private static readonly string[] TextExtensions = { ".json", ".xml", ".txt", ".md", ".csv", ".ini", ".resx" };

    private readonly string _dir;

    public NetworkPolicyTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-network-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void A25_EveryUrlAndHostLiteralInSourceAndResourcesIsAllowlisted()
    {
        var root = FindRepoRoot();
        var sources = ScanFiles(Path.Combine(root, "src"), new[] { ".cs" });
        Assert.NotEmpty(sources);
        var resources = ScanFiles(Path.Combine(root, "resources"), TextExtensions);
        var files = sources.Concat(resources).ToArray();

        var allowed = new HashSet<string>(
            NetworkPolicy.AllowedHosts.Concat(NetworkPolicy.AboutLinkHosts), StringComparer.OrdinalIgnoreCase)
        {
            "github.com",
            "release-assets.githubusercontent.com",
        };
        var hosts = new List<string>();
        foreach (var file in files)
        {
            var text = StripExemptNamespaces(File.ReadAllText(file));
            foreach (Match m in UrlLiteral.Matches(text)) hosts.Add(m.Groups["host"].Value.TrimEnd('.'));
            foreach (Match m in BareHostLiteral.Matches(text)) hosts.Add(m.Groups["host"].Value);
        }
        var disallowed = hosts.Where(h => !allowed.Contains(h)).Distinct().ToArray();
        Assert.Empty(disallowed);

        // T381: the exact vendor theme-pack URL is exempt from the banned-substring scan (host is allowlisted for the browser link);
        // every other occurrence of a banned substring is still flagged.
        var all = string.Concat(files.Select(f => StripExemptNamespaces(File.ReadAllText(f))));
        foreach (var banned in BannedSubstrings)
            Assert.DoesNotContain(banned, all, StringComparison.OrdinalIgnoreCase);

        // HttpClient may be constructed only in the single network factory (NetworkPolicy.cs).
        var ctorFiles = sources.Where(f => HttpClientCtor.IsMatch(File.ReadAllText(f)))
                               .Select(Path.GetFileName)
                               .ToArray();
        Assert.All(ctorFiles, name => Assert.Equal("NetworkPolicy.cs", name));
    }

    [Fact]
    public void A25_NamespaceExemption_IsExactLiteralOnly_OtherMicrosoftUrlsStillFlagged()
    {
        const string text = "a=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" b=\"http://schemas.microsoft.com/winfx/2006/xaml\" "
            + "c=\"http://schemas.microsoft.com/windows/2004/02/mit/task\" d=\"http://schemas.microsoft.com/other\" e=\"http://evil.microsoft.com/winfx/2006/xaml\"";
        var hosts = UrlLiteral.Matches(StripExemptNamespaces(text)).Select(m => m.Groups["host"].Value).ToArray();
        Assert.Equal(new[] { "schemas.microsoft.com", "evil.microsoft.com" }, hosts);
    }

    private static string StripExemptNamespaces(string text) => text
        .Replace(TaskSchedulerXmlNamespace, string.Empty, StringComparison.Ordinal)
        .Replace(WpfPresentationXmlNamespace, string.Empty, StringComparison.Ordinal)
        .Replace(WpfXamlXmlNamespace, string.Empty, StringComparison.Ordinal)
        // T381: only the exact allowlisted literals are exempt from the banned-substring scan; every other
        // turzx.com occurrence (any other URL, any other path on the host) is still flagged.
        .Replace(VendorThemePackUrl, string.Empty, StringComparison.Ordinal)
        .Replace("\"" + VendorThemeHost + "\"", string.Empty, StringComparison.Ordinal);

    [Fact]
    public async Task A26_ScriptedSessionAllFeaturesOn_OnlyAllowlistedHostsOverHttps()
    {
        var rec = new RecordingHandler();
        await ScriptedSession.RunAsync(NewOptions(_dir, WeatherSentinel, updates: true), rec);

        var seen = rec.Requests;
        Assert.Contains(seen, r => r.Uri.Host == "api.openweathermap.org");
        Assert.Contains(seen, r => r.Uri.Host == "api.github.com");
        Assert.All(seen, r => Assert.Contains(r.Uri.Host, NetworkPolicy.AllowedHosts));
        Assert.All(seen, r => Assert.Equal("https", r.Uri.Scheme));
    }

    [Fact]
    public async Task A26_UpdatesOffWithWeatherKey_ApiGithubNeverContacted()
    {
        var rec = new RecordingHandler();
        await ScriptedSession.RunAsync(NewOptions(_dir, WeatherSentinel, updates: false), rec);

        Assert.Contains(rec.Requests, r => r.Uri.Host == "api.openweathermap.org");
        Assert.DoesNotContain(rec.Requests, r => r.Uri.Host == "api.github.com");
    }

    [Fact]
    public async Task A26_CrossHostRedirectIsRefused()
    {
        var rec = new RecordingHandler
        {
            Responder = req => req.RequestUri!.Host == "api.github.com"
                ? Redirect("https://evil.example.net/steal")
                : new HttpResponseMessage(HttpStatusCode.OK),
        };
        using var client = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: true);

        bool refused;
        try
        {
            using var resp = await client.GetAsync("https://api.github.com/repos/example/project/releases/latest");
            refused = !resp.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            refused = true;
        }

        Assert.True(refused);
        Assert.DoesNotContain(rec.Requests, r => r.Uri.Host == "evil.example.net");
    }

    [Fact]
    public async Task A26_PlainHttpRequestIsRefusedBeforeTransport()
    {
        var rec = new RecordingHandler();
        using var client = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: true);

        try
        {
            using var resp = await client.GetAsync("http://api.openweathermap.org/data/2.5/weather");
        }
        catch (HttpRequestException)
        {
            // expected: refused by guard
        }

        Assert.DoesNotContain(rec.Requests, r => r.Uri.Scheme == "http");
    }

    [Fact]
    public async Task A27_WeatherKeyEmptyAndUpdatesOff_ZeroOutboundRequests()
    {
        var off = new RecordingHandler();
        await ScriptedSession.RunAsync(NewOptions(_dir, "", updates: false), off);
        Assert.Empty(off.Requests);

        // Non-vacuity: the same session with key and updates on must contact the network.
        var onDir = Path.Combine(_dir, "on");
        Directory.CreateDirectory(onDir);
        var on = new RecordingHandler();
        await ScriptedSession.RunAsync(NewOptions(onDir, WeatherSentinel, updates: true), on);
        Assert.NotEmpty(on.Requests);
    }

    // T905: font downloads (LookAlikeFontFetcher pinned URLs) go through the guard; FontHost is read by reflection so a missing symbol fails at runtime.
    private const string FontHostLiteral = "raw.githubusercontent.com";

    private static string? FontHostConst() =>
        typeof(NetworkPolicy).GetField("FontHost")?.GetRawConstantValue() as string;

    [Fact]
    public async Task T905_GuardPassesFontHostWithUpdatesOff()
    {
        Assert.Equal(FontHostLiteral, FontHostConst());
        Assert.Contains(FontHostLiteral, NetworkPolicy.AllowedHosts);

        var rec = new RecordingHandler { Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) };
        using var client = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: false);

        using var resp = await client.GetAsync("https://RAW.githubusercontent.com/Fonts/x/y.ttf");

        Assert.True(resp.IsSuccessStatusCode);
        var only = Assert.Single(rec.Requests);
        Assert.Equal(FontHostLiteral, only.Uri.Host, ignoreCase: true);
        Assert.Equal("https", only.Uri.Scheme);
    }

    [Fact]
    public async Task T905_GuardRefusesLookalikeHttpAndUpdateHost()
    {
        var refused = new[]
        {
            "http://raw.githubusercontent.com/x",
            "https://raw.githubusercontent.com.evil.example.net/x",
            "https://raw.githubusercontent.com./x",
            "https://objects.githubusercontent.com/x",
            "https://githubusercontent.com/x",
            "https://api.github.com/x",
        };
        var rec = new RecordingHandler { Responder = _ => new HttpResponseMessage(HttpStatusCode.OK) };
        using var client = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: false);

        foreach (var url in refused)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));
        }
        Assert.Empty(rec.Requests);

        // Non-vacuity: api.github.com reaches the transport once update checks are on.
        using var online = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: true);
        using var resp = await online.GetAsync("https://api.github.com/x");
        Assert.Single(rec.Requests);
    }

    [Fact]
    public async Task T905_FontHostRedirectsStaySameHost()
    {
        var rec = new RecordingHandler
        {
            Responder = req => req.RequestUri!.AbsolutePath switch
            {
                "/abs" => Redirect("https://raw.githubusercontent.com/Fonts/final.ttf"),
                "/rel" => RedirectRelative("/Fonts/final.ttf"),
                _ => new HttpResponseMessage(HttpStatusCode.OK),
            },
        };
        using var client = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: false);

        using (var abs = await client.GetAsync("https://raw.githubusercontent.com/abs"))
        {
            Assert.True(abs.IsSuccessStatusCode);
        }
        using (var rel = await client.GetAsync("https://raw.githubusercontent.com/rel"))
        {
            Assert.True(rel.IsSuccessStatusCode);
        }

        Assert.Equal(new[] { "/abs", "/Fonts/final.ttf", "/rel", "/Fonts/final.ttf" },
            rec.Requests.Select(r => r.Uri.AbsolutePath).ToArray());
        Assert.All(rec.Requests, r => Assert.Equal(FontHostLiteral, r.Uri.Host));

        // Escapes: allowlisted other host, foreign host, http on the same host. Refused; target never reaches transport.
        var escapes = new[]
        {
            "https://api.openweathermap.org/data/2.5/weather",
            "https://evil.example.net/steal",
            "http://raw.githubusercontent.com/Fonts/plain.ttf",
        };
        foreach (var target in escapes)
        {
            var hop = new RecordingHandler
            {
                Responder = req => req.RequestUri!.AbsolutePath == "/start"
                    ? Redirect(target)
                    : new HttpResponseMessage(HttpStatusCode.OK),
            };
            using var c = NetworkPolicy.CreateClient(hop, AppVersion, updateChecksEnabled: false);

            await Assert.ThrowsAsync<HttpRequestException>(() => c.GetAsync("https://raw.githubusercontent.com/start"));

            var only = Assert.Single(hop.Requests);
            Assert.Equal(FontHostLiteral, only.Uri.Host);
        }
    }

    private const string UpdateRoot = "https://github.com/Horatius80/Open-TURZX-OWM/releases/download/";
    private const string UpdateStart = UpdateRoot + "v0.2.0/OpenTURZX-0.2.0-win-x64.zip";
    private const string AssetAddress = "https://release-assets.githubusercontent.com/file?sig=a%2Fb";

    private static HttpResponseMessage Status(int code, string? location = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)code);
        if (location is not null) response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    [Fact]
    public void UpdateDownload_HasNoTotalTimeout_GeneralClientKeepsTenSeconds()
    {
        using var update = NetworkPolicy.CreateUpdateDownloadClient(new RecordingHandler(), AppVersion);
        using var general = NetworkPolicy.CreateClient(new RecordingHandler(), AppVersion, updateChecksEnabled: true);

        Assert.Equal(Timeout.InfiniteTimeSpan, update.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(10), general.Timeout);
        Assert.Equal("OpenTURZX/1.0.0", update.DefaultRequestHeaders.UserAgent.ToString());
    }

    [Theory]
    [InlineData("http://github.com/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://api.github.com/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://raw.githubusercontent.com/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://release-assets.githubusercontent.com/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://github.com.evil.example.net/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://github.com./Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://github.com:8443/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://u:p@github.com/Horatius80/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://github.com/other/Open-TURZX-OWM/releases/download/v1/x.zip")]
    [InlineData("https://github.com/Horatius80/Open-TURZX-OWM/releases/tag/v1")]
    [InlineData(UpdateRoot + "../../x")]
    [InlineData(UpdateRoot + "..%2F..%2Fx")]
    public async Task UpdateDownload_StartOutsideReleasePathIsRefusedBeforeTransport(string url)
    {
        var rec = new RecordingHandler();
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));

        Assert.Empty(rec.Requests);
    }

    [Theory]
    [InlineData(UpdateStart)]
    [InlineData("https://GitHub.com/horatius80/OPEN-TURZX-OWM/Releases/Download/v0.2.0/CHANGELOG.md")]
    public async Task UpdateDownload_StartIsAcceptedInAnyLetterCase(string url)
    {
        var rec = new RecordingHandler();
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);

        using var resp = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Single(rec.Requests);
    }

    [Theory]
    [InlineData("https://evil.example.net/steal")]
    [InlineData("https://objects.githubusercontent.com/file")]
    [InlineData("https://release-assets.githubusercontent.com.evil.example.net/file")]
    [InlineData(UpdateStart)]
    [InlineData("/Horatius80/Open-TURZX-OWM/releases/download/v0.2.0/other.zip")]
    [InlineData("//[")]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("https://release-assets.githubusercontent.com:8443/file")]
    [InlineData("https://u:p@release-assets.githubusercontent.com/file")]
    public async Task UpdateDownload_RedirectToAnyOtherAddressIsRefused(string target)
    {
        var body = new DisposeProbe();
        var rec = new RecordingHandler
        {
            Responder = _ =>
            {
                var redirect = Status(302, target);
                redirect.Content = body;
                return redirect;
            },
        };
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(UpdateStart));

        Assert.Equal(UpdateStart, Assert.Single(rec.Requests).Uri.AbsoluteUri);
        Assert.True(body.Disposed);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task UpdateDownload_RedirectToAssetHostIsFollowedWithUserAgentOnly(int code)
    {
        var headers = new List<string>();
        var body = new DisposeProbe();
        var rec = new RecordingHandler
        {
            Responder = req =>
            {
                headers.Add(string.Join("|", req.Headers.Select(h => h.Key + "=" + string.Join(" ", h.Value)).Order(StringComparer.Ordinal)));
                if (req.RequestUri!.Host != "github.com") return new HttpResponseMessage(HttpStatusCode.OK);
                var redirect = Status(code, AssetAddress);
                redirect.Content = body;
                return redirect;
            },
        };
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);
        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateStart);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer token");
        request.Headers.TryAddWithoutValidation("Cookie", "a=b");
        request.Headers.Host = "github.com";

        using var resp = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(new[] { UpdateStart, AssetAddress }, rec.Requests.Select(r => r.Uri.AbsoluteUri).ToArray());
        Assert.All(rec.Requests, r => Assert.Equal("GET", r.Method));
        Assert.Contains("Authorization=Bearer token", headers[0], StringComparison.Ordinal);
        Assert.Equal("User-Agent=OpenTURZX/1.0.0", headers[1]);
        Assert.True(body.Disposed);
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/second")]
    [InlineData("/second")]
    [InlineData("https://evil.example.net/steal")]
    [InlineData(UpdateStart)]
    public async Task UpdateDownload_SecondRedirectIsRefused(string second)
    {
        var rec = new RecordingHandler
        {
            Responder = req => Status(302, req.RequestUri!.Host == "github.com" ? AssetAddress : second),
        };
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(UpdateStart));

        Assert.Equal(new[] { UpdateStart, AssetAddress }, rec.Requests.Select(r => r.Uri.AbsoluteUri).ToArray());
    }

    [Theory]
    [InlineData(302)]
    [InlineData(404)]
    public async Task UpdateDownload_ResponseWithoutRedirectTargetIsReturnedUnchanged(int code)
    {
        var answer = Status(code);
        var rec = new RecordingHandler { Responder = _ => answer };
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);

        using var resp = await client.GetAsync(UpdateStart);

        Assert.Same(answer, resp);
        Assert.Equal(code, (int)resp.StatusCode);
        Assert.Single(rec.Requests);
    }

    [Fact]
    public void UpdateDownload_SynchronousSendIsRefusedBeforeTransport()
    {
        var rec = new RecordingHandler();
        using var client = NetworkPolicy.CreateUpdateDownloadClient(rec, AppVersion);
        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateStart);

        Assert.Throws<NotSupportedException>(() => client.Send(request));

        Assert.Empty(rec.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateDownload_TransportIsDisposedOnlyWhenOwned(bool owned)
    {
        var transport = new DisposeProbeHandler();

        NetworkPolicy.CreateUpdateDownloadClient(transport, AppVersion, disposeTransport: owned).Dispose();

        Assert.Equal(owned, transport.Disposed);
    }

    [Fact]
    public async Task GeneralClient_RefusesDownloadHostAndRedirectToAssetHost()
    {
        Assert.DoesNotContain("github.com", NetworkPolicy.AllowedHosts);
        Assert.DoesNotContain("release-assets.githubusercontent.com", NetworkPolicy.AllowedHosts);

        var rec = new RecordingHandler { Responder = _ => Redirect(AssetAddress) };
        using var client = NetworkPolicy.CreateClient(rec, AppVersion, updateChecksEnabled: true);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(UpdateStart));
        Assert.Empty(rec.Requests);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://api.github.com/x"));
        Assert.Equal("api.github.com", Assert.Single(rec.Requests).Uri.Host);
    }

    private sealed class DisposeProbe : ByteArrayContent
    {
        public DisposeProbe() : base(Array.Empty<byte>()) { }

        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class DisposeProbeHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static HttpResponseMessage RedirectRelative(string path)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(path, UriKind.Relative);
        return response;
    }

    private ScriptedSessionOptions NewOptions(string dir, string key, bool updates) => new()
    {
        SettingsDir = dir,
        WeatherKey = key,
        UpdateCheckEnabled = updates,
        Clock = () => T0,
        AppVersion = AppVersion,
    };

    private static HttpResponseMessage Redirect(string target)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(target);
        return response;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string[] ScanFiles(string dir, string[] extensions)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }
}

internal sealed record RecordedRequest(string Method, Uri Uri);

// Recording transport: stands in for the network below the guard. Shared by the S08 network tests.
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<RecordedRequest> _seen = new();

    public Func<HttpRequestMessage, HttpResponseMessage>? Responder { get; init; }

    public IReadOnlyList<RecordedRequest> Requests => _seen.ToArray();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Send(request, cancellationToken));

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _seen.Enqueue(new RecordedRequest(request.Method.Method, request.RequestUri!));
        return Responder?.Invoke(request)
            ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
    }
}
