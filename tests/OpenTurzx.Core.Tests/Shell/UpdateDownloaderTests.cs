// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// Every download runs against a fake transport below the real download guard. No test touches the network.
public sealed class UpdateDownloaderTests : IDisposable
{
    private const string StartUrl = "https://github.com/Horatius80/Open-TURZX-OWM/releases/download/v0.2.0/OpenTURZX-0.2.0-win-x64.zip";
    private const string AssetHostUrl = "https://release-assets.githubusercontent.com/x?sig=1";
    private const int BlockSize = 1000;
    private static readonly Version AppVersion = new(1, 0, 0);
    private static readonly TimeSpan ShortLimit = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(30);

    private readonly string _dir;
    private readonly string _path;

    public UpdateDownloaderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-update-download-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "package.zip");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Limits_Are512MiBAnd30Seconds()
    {
        Assert.Equal(536870912L, UpdateDownloader.MaxPackageBytes);
        Assert.Equal(TimeSpan.FromSeconds(30), UpdateDownloader.DefaultDataTimeout);
    }

    [Fact]
    public async Task NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>("http", () => new UpdateDownloader(null!));
        using var client = Client(Serve(Body(1)));
        var downloader = new UpdateDownloader(client);
        await Assert.ThrowsAsync<ArgumentNullException>("asset", () => downloader.DownloadAsync(null!, _path));
        await Assert.ThrowsAsync<ArgumentNullException>("targetPath", () => downloader.DownloadAsync(Asset(Body(1)), null!));
    }

    [Fact]
    public async Task CorrectFile_IsSavedAndProgressReaches100()
    {
        byte[] body = Body(200_000);
        var handler = Serve(body);
        var progress = new Collector();

        Assert.Equal(UpdateDownloadResult.Ok, await Run(handler, Asset(body), progress: progress));

        Assert.Equal(body, File.ReadAllBytes(_path));
        int[] percents = progress.Seen.Select(p => p.Percent).ToArray();
        Assert.True(percents.Length > 2, "several blocks give several reports");
        Assert.Equal(0, percents[0]);
        Assert.Equal(100, percents[^1]);
        Assert.Equal(percents.Distinct().Order(), percents);
        Assert.Equal(new UpdateDownloadProgress(200_000, 200_000), progress.Seen[^1]);
        Assert.Equal(new RecordedRequest("GET", new Uri(StartUrl)), Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task UpperCaseDigest_IsAccepted()
    {
        byte[] body = Body(5000);
        var asset = Asset(body) with { Sha256 = System.Convert.ToHexString(SHA256.HashData(body)) };

        Assert.Equal(UpdateDownloadResult.Ok, await Run(Serve(body), asset));
        Assert.Equal(body, File.ReadAllBytes(_path));
    }

    [Fact]
    public async Task BodyOfExactlyTheLimit_IsAccepted()
    {
        byte[] body = Body(5000);

        Assert.Equal(UpdateDownloadResult.Ok, await Run(Serve(body), Asset(body), maxBytes: body.Length));
        Assert.Equal(body, File.ReadAllBytes(_path));
    }

    [Fact]
    public async Task RedirectToTheAssetHost_IsFollowed()
    {
        byte[] body = Body(5000);
        var handler = new FakeHandler((request, _) => Task.FromResult(
            request.RequestUri == new Uri(StartUrl) ? Redirect(AssetHostUrl) : Ok(new ByteArrayContent(body))));

        Assert.Equal(UpdateDownloadResult.Ok, await Run(handler, Asset(body)));
        Assert.Equal(new[] { new Uri(StartUrl), new Uri(AssetHostUrl) }, handler.Requests.Select(r => r.Uri));
        Assert.Equal(body, File.ReadAllBytes(_path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MissingDigest_SendsNoRequest(string? digest)
    {
        byte[] body = Body(5000);
        var handler = Serve(body);

        Assert.Equal(UpdateDownloadResult.MissingDigest, await Run(handler, Asset(body) with { Sha256 = digest }));
        Assert.Empty(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task WrongDigest_DeletesTheFile()
    {
        byte[] body = Body(5000);
        byte[] changed = Body(5000);
        changed[2500] ^= 1;

        Assert.Equal(UpdateDownloadResult.WrongDigest, await Run(Serve(changed), Asset(body)));
        AssertNoFile();
    }

    [Fact]
    public async Task ShortBody_IsAWrongDigest()
    {
        byte[] body = Body(5000);

        Assert.Equal(UpdateDownloadResult.WrongDigest, await Run(Serve(body[..4000]), Asset(body)));
        AssertNoFile();
    }

    [Fact]
    public async Task AssetOverTheDefaultLimit_SendsNoRequest()
    {
        var handler = Serve(Body(10));
        var asset = Asset(Body(10)) with { Size = UpdateDownloader.MaxPackageBytes + 1 };

        Assert.Equal(UpdateDownloadResult.TooLarge, await Run(handler, asset));
        Assert.Empty(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task ContentLengthOverTheAssetSize_IsTooLargeBeforeTheBodyIsRead()
    {
        bool read = false;
        var handler = new FakeHandler((_, _) =>
        {
            var content = new StreamContent(new ScriptedStream((_, _) =>
            {
                read = true;
                return Task.FromResult(Array.Empty<byte>());
            }));
            content.Headers.ContentLength = 5001;
            return Task.FromResult(Ok(content));
        });

        Assert.Equal(UpdateDownloadResult.TooLarge, await Run(handler, Asset(Body(5000))));
        Assert.False(read);
        AssertNoFile();
    }

    // The digest matches the whole body, so only the size rule can refuse it.
    [Theory]
    [InlineData(5000, 5000)]
    [InlineData(4000, UpdateDownloader.MaxPackageBytes)]
    public async Task UnknownLengthWithTooManyBytes_IsTooLarge(long assetSize, long maxBytes)
    {
        byte[] body = Body(5001);
        var handler = ServeStream((index, _) => Task.FromResult(Block(body, index)));

        Assert.Equal(UpdateDownloadResult.TooLarge,
            await Run(handler, Asset(body) with { Size = assetSize }, maxBytes: maxBytes));
        AssertNoFile();
    }

    [Fact]
    public async Task HeadersThatNeverCome_AreAStall()
    {
        var handler = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Ok(new ByteArrayContent(Body(1)));
        });

        Assert.Equal(UpdateDownloadResult.Stalled, await Run(handler, Asset(Body(5000)), ShortLimit));
        Assert.Single(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task BodyThatStops_IsAStall()
    {
        byte[] body = Body(5000);
        var progress = new Collector();
        var handler = ServeStream(async (index, ct) =>
        {
            if (index > 0) await Task.Delay(Timeout.Infinite, ct);
            return Block(body, index);
        });

        Assert.Equal(UpdateDownloadResult.Stalled, await Run(handler, Asset(body), ShortLimit, progress: progress));
        Assert.Equal(BlockSize, progress.Seen[^1].Received);
        AssertNoFile();
    }

    [Fact]
    public async Task SlowButSteadyBody_IsNotAStall()
    {
        byte[] body = Body(6 * BlockSize);
        var handler = ServeStream(async (index, ct) =>
        {
            byte[] block = Block(body, index);
            if (block.Length > 0) await Task.Delay(500, ct);
            return block;
        });

        Assert.Equal(UpdateDownloadResult.Ok, await Run(handler, Asset(body), TimeSpan.FromSeconds(2)));
        Assert.Equal(body, File.ReadAllBytes(_path));
    }

    [Fact]
    public async Task CancelledBeforeTheCall_SendsNoRequest()
    {
        byte[] body = Body(5000);
        var handler = Serve(body);

        Assert.Equal(UpdateDownloadResult.Cancelled, await Run(handler, Asset(body), token: new CancellationToken(true)));
        Assert.Empty(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task CancelledWhileWaitingForHeaders()
    {
        using var cancel = new CancellationTokenSource();
        var handler = new FakeHandler(async (_, ct) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            return Ok(new ByteArrayContent(Body(1)));
        });

        Assert.Equal(UpdateDownloadResult.Cancelled, await Run(handler, Asset(Body(5000)), token: cancel.Token));
        Assert.Single(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task CancelledWhileWaitingForTheNextBlock()
    {
        byte[] body = Body(5000);
        using var cancel = new CancellationTokenSource();
        var handler = ServeStream(async (index, ct) =>
        {
            if (index > 0)
            {
                cancel.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return Block(body, index);
        });

        Assert.Equal(UpdateDownloadResult.Cancelled, await Run(handler, Asset(body), token: cancel.Token));
        AssertNoFile();
    }

    [Fact]
    public async Task CancelledFromTheProgressCallback()
    {
        byte[] body = Body(5000);
        using var cancel = new CancellationTokenSource();
        var progress = new Collector(p => { if (p.Received > 0) cancel.Cancel(); });
        var handler = ServeStream((index, _) => Task.FromResult(Block(body, index)));

        Assert.Equal(UpdateDownloadResult.Cancelled, await Run(handler, Asset(body), progress: progress, token: cancel.Token));
        AssertNoFile();
    }

    [Fact]
    public async Task NotFound_Fails()
    {
        byte[] body = Body(5000);
        var handler = new FakeHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent(body) }));

        Assert.Equal(UpdateDownloadResult.Failed, await Run(handler, Asset(body)));
        AssertNoFile();
    }

    [Fact]
    public async Task RefusedStartAddress_Fails()
    {
        byte[] body = Body(5000);
        var handler = Serve(body);
        var asset = Asset(body) with { Url = new Uri(StartUrl.Replace("https://", "http://")) };

        Assert.Equal(UpdateDownloadResult.Failed, await Run(handler, asset));
        Assert.Empty(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task RedirectToAnotherHost_Fails()
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(Redirect("https://evil.example.net/x.zip")));

        Assert.Equal(UpdateDownloadResult.Failed, await Run(handler, Asset(Body(5000))));
        Assert.Single(handler.Requests);
        AssertNoFile();
    }

    [Fact]
    public async Task TransportError_Fails()
    {
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("no connection"));

        Assert.Equal(UpdateDownloadResult.Failed, await Run(handler, Asset(Body(5000))));
        AssertNoFile();
    }

    [Fact]
    public async Task ReadErrorInTheBody_Fails()
    {
        byte[] body = Body(5000);
        var progress = new Collector();
        var handler = ServeStream((index, _) =>
            index == 0 ? Task.FromResult(Block(body, 0)) : throw new IOException("connection lost"));

        Assert.Equal(UpdateDownloadResult.Failed, await Run(handler, Asset(body), progress: progress));
        Assert.Equal(BlockSize, progress.Seen[^1].Received);
        AssertNoFile();
    }

    [Fact]
    public async Task MissingTargetFolder_Fails()
    {
        byte[] body = Body(5000);
        string path = Path.Combine(_dir, "missing", "package.zip");

        Assert.Equal(UpdateDownloadResult.Failed, await Run(Serve(body), Asset(body), path: path));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task ExistingTargetFile_FailsAndStaysUnchanged()
    {
        byte[] body = Body(5000);
        byte[] existing = { 1, 2, 3 };
        File.WriteAllBytes(_path, existing);

        Assert.Equal(UpdateDownloadResult.Failed, await Run(Serve(body), Asset(body)));
        Assert.Equal(existing, File.ReadAllBytes(_path));
    }

    [Fact]
    public async Task ThrowingProgressCallback_IsPassedOnAndLeavesNoFile()
    {
        byte[] body = Body(5000);
        bool existed = false;
        var progress = new Collector(_ =>
        {
            existed = File.Exists(_path);
            throw new InvalidOperationException("callback");
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Serve(body), Asset(body), progress: progress));
        Assert.Equal("callback", error.Message);
        Assert.True(existed);
        AssertNoFile();
    }

    private async Task<UpdateDownloadResult> Run(HttpMessageHandler handler, UpdateAsset asset, TimeSpan? dataTimeout = null,
        long maxBytes = UpdateDownloader.MaxPackageBytes, IProgress<UpdateDownloadProgress>? progress = null,
        string? path = null, CancellationToken token = default)
    {
        using var client = Client(handler);
        return await new UpdateDownloader(client, dataTimeout, maxBytes)
            .DownloadAsync(asset, path ?? _path, progress, token).WaitAsync(TestLimit);
    }

    private void AssertNoFile() => Assert.False(File.Exists(_path));

    private static HttpClient Client(HttpMessageHandler handler) => NetworkPolicy.CreateUpdateDownloadClient(handler, AppVersion);

    private static byte[] Body(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 31 % 251)).ToArray();

    private static byte[] Block(byte[] body, int index) => body.Skip(index * BlockSize).Take(BlockSize).ToArray();

    private static UpdateAsset Asset(byte[] body) => new("OpenTURZX-0.2.0-win-x64.zip", new Uri(StartUrl), body.Length,
        System.Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant());

    private static HttpResponseMessage Ok(HttpContent content) => new(HttpStatusCode.OK) { Content = content };

    private static HttpResponseMessage Redirect(string target)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(target);
        return response;
    }

    private static RecordingHandler Serve(byte[] body) => new() { Responder = _ => Ok(new ByteArrayContent(body)) };

    private static FakeHandler ServeStream(Func<int, CancellationToken, Task<byte[]>> nextBlock) =>
        new((_, _) => Task.FromResult(Ok(new StreamContent(new ScriptedStream(nextBlock)))));

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

        public List<RecordedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(request.Method.Method, request.RequestUri!));
            return _respond(request, cancellationToken);
        }
    }

    // Returns one scripted block per read. An empty block ends the body. The length is unknown to the client.
    private sealed class ScriptedStream : Stream
    {
        private readonly Func<int, CancellationToken, Task<byte[]>> _nextBlock;
        private int _index;

        public ScriptedStream(Func<int, CancellationToken, Task<byte[]>> nextBlock) => _nextBlock = nextBlock;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] block = await _nextBlock(_index++, cancellationToken);
            block.CopyTo(buffer);
            return block.Length;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Collector : IProgress<UpdateDownloadProgress>
    {
        private readonly Action<UpdateDownloadProgress>? _onReport;

        public Collector(Action<UpdateDownloadProgress>? onReport = null) => _onReport = onReport;

        public List<UpdateDownloadProgress> Seen { get; } = new();

        public void Report(UpdateDownloadProgress value)
        {
            Seen.Add(value);
            _onReport?.Invoke(value);
        }
    }
}
