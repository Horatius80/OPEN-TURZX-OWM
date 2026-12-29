// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I3b RED tests: HelperArgs parse/validate and HLP5 pipe name. Pure logic, no pipe, no UAC.
public sealed class HelperArgsTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    private static List<string> Args(string nonce = Nonce, string pid = "4242", string sid = UserSid)
    {
        return new List<string>
        {
            "--pipe-nonce", nonce,
            "--parent-pid", pid,
            "--user-sid", sid,
        };
    }

    [Fact]
    public void Parse_ValidArgs_ReturnsOptionsWithoutError()
    {
        var result = HelperArgs.Parse(Args());

        Assert.Null(result.Error);
        Assert.NotNull(result.Options);
        Assert.Equal(Nonce, result.Options!.Nonce);
        Assert.Equal(4242, result.Options.ParentPid);
        Assert.Equal(UserSid, result.Options.UserSid);
    }

    [Theory]
    [InlineData("0011223344556677889900aabbccddee0")] // 33 chars
    [InlineData("00112233445566778899aabbccddee")] // 30 chars
    [InlineData("0011223344556677889900aabbccddeg")] // 32 chars, non-hex 'g'
    public void Parse_NonceNotThirtyTwoHexChars_IsRejected(string nonce)
    {
        var result = HelperArgs.Parse(Args(nonce: nonce));

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("--pipe-nonce")]
    [InlineData("--parent-pid")]
    [InlineData("--user-sid")]
    public void Parse_MissingArg_IsRejected(string flagToDrop)
    {
        var args = Args();
        var index = args.IndexOf(flagToDrop);
        Assert.True(index >= 0, "fixture must contain the flag");
        args.RemoveRange(index, 2);

        var result = HelperArgs.Parse(args);

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("42.5")]
    [InlineData("")]
    public void Parse_NonNumericParentPid_IsRejected(string pid)
    {
        var result = HelperArgs.Parse(Args(pid: pid));

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("not-a-sid")]
    [InlineData("S-1-5-")]
    [InlineData("1-5-21-1001")]
    public void Parse_MalformedUserSid_IsRejected(string sid)
    {
        var result = HelperArgs.Parse(Args(sid: sid));

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void Parse_UnknownExtraArg_IsRejected()
    {
        var args = Args();
        args.Add("--verbose");

        var result = HelperArgs.Parse(args);

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void PipeName_IsBuiltFromUserSidAndNonce()
    {
        var name = HelperArgs.PipeName(UserSid, Nonce);

        Assert.Equal("OpenTURZX.Helper." + UserSid + "." + Nonce, name);
    }
}
