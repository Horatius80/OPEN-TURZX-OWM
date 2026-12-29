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
            NetworkPolicy.AllowedHosts.Concat(NetworkPolicy.AboutLinkHosts), StringComparer.OrdinalIgnoreCase);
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

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _seen.Enqueue(new RecordedRequest(request.Method.Method, request.RequestUri!));
        var response = Responder?.Invoke(request)
            ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        return Task.FromResult(response);
    }
}
