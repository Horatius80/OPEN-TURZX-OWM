// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S34 "Nemesis RETHINK - CEO answers" item 1 (+ S08 HLP5 pipe name, HLP6 client pid).
// RED tests for helper arg/pipe hardening. Seam-missing REDs use reflection so the test project keeps compiling.
public sealed class HelperHardeningTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string OtherSid = "S-1-5-21-9999999999-8888888888-7777777777-1002";
    private const int HelperPid = 7777;

    private static List<string> Args(string nonce = Nonce, string pid = "4242", string sid = UserSid)
    {
        return new List<string>
        {
            "--pipe-nonce", nonce,
            "--parent-pid", pid,
            "--user-sid", sid,
        };
    }

    // ---- (1) strict arg parser: injection-like values -------------------------------------------------

    [Theory]
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001\n")] // RED: '$' in regex matches before a final LF
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001\r\n")] // RED: same
    [InlineData("S-1-5-21-١111111111-2222222222-3333333333-1001")] // RED: Unicode Nd digit matched by \d
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001; calc")]
    [InlineData("\"S-1-5-21-1111111111-2222222222-3333333333-1001\"")]
    [InlineData("S-1-5-21-1111111111 2222222222")]
    [InlineData("..\\..\\Windows\\S-1-5-21-1001")]
    public void Parse_InjectionLikeUserSid_IsRejected(string sid)
    {
        var result = HelperArgs.Parse(Args(sid: sid));

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-7")]
    [InlineData("+42")]
    [InlineData(" 42")]
    [InlineData("42 ")]
    [InlineData("4242;calc")]
    [InlineData("0x1092")]
    [InlineData("2147483648")]
    public void Parse_ZeroNegativeOrInjectedParentPid_IsRejected(string pid)
    {
        var result = HelperArgs.Parse(Args(pid: pid));

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("00112233445566778899aabbccddee ff")]
    [InlineData("00112233445566778899aabbccddee\";")]
    [InlineData("..\\00112233445566778899aabbccddeef")]
    [InlineData("00112233445566778899aabbccddeeff\n")]
    public void Parse_InjectionLikeNonce_IsRejected(string nonce)
    {
        var result = HelperArgs.Parse(Args(nonce: nonce));

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("--pipe-nonce")]
    [InlineData("--parent-pid")]
    [InlineData("--user-sid")]
    public void Parse_DuplicateArg_IsRejected(string flag)
    {
        var args = Args();
        args.Add(flag);
        args.Add("x");

        var result = HelperArgs.Parse(args);

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    // ---- (1) helper refuses to start: exit code, no pipe ----------------------------------------------

    private sealed class RecordingPipeFactory : IHelperPipeFactory
    {
        public List<string> Names { get; } = new();

        public async Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken)
        {
            Names.Add(pipeName);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return Stream.Null;
        }
    }

    private sealed class CompletedParent : IParentProcessMonitor
    {
        public Task WaitForExitAsync(int pid, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NeverExitingParent : IParentProcessMonitor
    {
        public Task WaitForExitAsync(int pid, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);
    }

    // Sessions, registry, pipeline and clock are only touched after a successful parse; these tests never reach them.
    private sealed class FakeProbe : IParentProcessProbe
    {
        public bool IsRunningWithImage(int pid, string imageName) => false;
    }

    // The probe is checked once at startup (no clock needed); tests that exercise the pipe use a null probe (check skipped).
    private static HelperHost NewHost(IHelperPipeFactory pipes, IParentProcessMonitor parent, IParentProcessProbe? probe = null) =>
        new(pipes, parent, null!, null!, null!, null!, HelperPid, "test", null, null, null, null, probe);

    [Fact]
    public async Task RunAsync_UserSidWithTrailingNewline_RefusesBeforeAnyPipe()
    {
        var pipes = new RecordingPipeFactory();
        var host = NewHost(pipes, new CompletedParent());

        var exitCode = await host.RunAsync(Args(sid: UserSid + "\n"), CancellationToken.None);

        Assert.NotEqual(0, exitCode);
        Assert.Empty(pipes.Names);
    }

    // ---- (2) user SID argument is ignored --------------------------------------------------------------

    [Fact]
    public async Task RunAsync_PipeNameDoesNotCarryUserSidArgument()
    {
        var pipes = new RecordingPipeFactory();
        var host = NewHost(pipes, new CompletedParent());

        await host.RunAsync(Args(sid: OtherSid), CancellationToken.None);

        Assert.Single(pipes.Names);
        Assert.DoesNotContain(OtherSid, pipes.Names[0]);
    }

    [Fact]
    public void TokenSidSeam_Exists_ForUserSidFromProcessToken()
    {
        var seam = FindSeam("IHelperTokenIdentity");

        Assert.True(seam is not null, "seam missing: OpenTurzx.Core.Helper.IHelperTokenIdentity (S34 item 1: pipe SID from process token, arg ignored)");
        Assert.True(seam!.IsInterface, "IHelperTokenIdentity must be an interface with a GetUserSid() seam");
    }

    // ---- (3) first-instance pipe semantics ----------------------------------------------------------------

    [Fact]
    public void FirstInstanceSeam_Exists_ForPipeCreation()
    {
        var seam = FindSeam("IHelperPipeFirstInstance");

        Assert.True(seam is not null, "seam missing: OpenTurzx.Core.Helper.IHelperPipeFirstInstance (S34 item 1: pre-existing pipe name -> helper refuses)");
        Assert.True(seam!.IsInterface, "IHelperPipeFirstInstance must be an interface");
    }

    // ---- (4) parent check -----------------------------------------------------------------------------------

    [Fact]
    public async Task RunAsync_ParentNotOpenTurzxImage_ExitsWithin10Seconds()
    {
        using var cts = new CancellationTokenSource();
        var host = NewHost(new RecordingPipeFactory(), new NeverExitingParent(), new FakeProbe());

        var run = host.RunAsync(Args(), cts.Token);
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
        cts.Cancel();

        Assert.True(ReferenceEquals(finished, run), "helper still running after 10 s with a parent that is not a running OpenTURZX.exe (S34 item 1)");
    }

    [Fact]
    public void ParentImageProbeSeam_Exists_ForParentCheck()
    {
        var seam = FindSeam("IParentProcessProbe");

        Assert.True(seam is not null, "seam missing: OpenTurzx.Core.Helper.IParentProcessProbe (S34 item 1: parent running + image name OpenTURZX.exe, fake clock 10 s)");
        Assert.True(seam!.IsInterface, "IParentProcessProbe must be an interface");
    }

    private static Type? FindSeam(string simpleName) =>
        typeof(HelperHost).Assembly.GetType("OpenTurzx.Core.Helper." + simpleName);
}
