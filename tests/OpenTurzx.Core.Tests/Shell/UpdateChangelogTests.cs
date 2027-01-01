// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// The changelog file holds one section per language. The app shows its own language, else English.
public sealed class UpdateChangelogTests
{
    private static readonly string[] Codes = { "en", "cs", "sk", "hu", "zh-Hans", "zh-Hant", "fr", "de", "ja", "ko", "it", "pl", "ua" };

    public static TheoryData<string, string> CodesAndLineEndings()
    {
        var data = new TheoryData<string, string>();
        foreach (string code in Codes)
        {
            data.Add(code, "\n");
            data.Add(code, "\r\n");
        }
        return data;
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    private static string AllSections(string newline) => string.Join(newline,
        Codes.SelectMany(c => new[] { $"<!-- lang:{c} -->", $"## Heading {c}", "", $"- change {c}", "" }));

    [Fact]
    public void Section_order_lists_the_thirteen_languages_in_file_order() => Assert.Equal(Codes, UpdateChangelog.SectionOrder);

    [Fact]
    public void Size_limit_is_256_KiB() => Assert.Equal(262144, UpdateChangelog.MaxBytes);

    [Theory]
    [MemberData(nameof(CodesAndLineEndings))]
    public void Each_language_gets_its_own_section(string code, string newline)
    {
        Assert.Equal(Lines($"## Heading {code}", "", $"- change {code}"), UpdateChangelog.Select(AllSections(newline), code));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("xx")]
    [InlineData("")]
    public void Missing_or_unknown_language_falls_back_to_English(string language)
    {
        string text = Lines("<!-- lang:cs -->", "- zmena", "<!-- lang:en -->", "- change");

        Assert.Equal("- change", UpdateChangelog.Select(text, language));
    }

    [Theory]
    [InlineData("CS", "- zmena")]
    [InlineData("zh-hans", "- gai")]
    public void Language_code_case_is_ignored(string language, string expected)
    {
        string text = Lines("<!-- lang:en -->", "- change", "<!-- lang:cs -->", "- zmena", "<!-- lang:zh-Hans -->", "- gai");

        Assert.Equal(expected, UpdateChangelog.Select(text, language));
    }

    [Fact]
    public void Neither_the_language_nor_English_gives_null()
    {
        Assert.Null(UpdateChangelog.Select(Lines("<!-- lang:cs -->", "- zmena"), "de"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n\r\n")]
    [InlineData("## Release\n\n- change without any language marker")]
    public void Empty_text_or_text_without_markers_gives_null(string text)
    {
        Assert.Null(UpdateChangelog.Select(text, "en"));
    }

    [Fact]
    public void First_of_repeated_markers_wins()
    {
        string text = Lines("<!-- lang:cs -->", "- first", "<!-- lang:en -->", "- change", "<!-- lang:cs -->", "- second");

        Assert.Equal("- first", UpdateChangelog.Select(text, "cs"));
    }

    [Fact]
    public void Marker_lines_never_reach_the_result()
    {
        string text = "  <!-- lang:en -->  \r\n- one\r\n- two\r\n\t<!-- lang:xx -->\r\n- other\r\n";

        Assert.Equal("- one\n- two", UpdateChangelog.Select(text, "en"));
    }

    [Fact]
    public void Marker_text_inside_a_line_is_ordinary_text()
    {
        string text = Lines("<!-- lang:en -->", "- sections start with <!-- lang:cs -->", "- more");

        Assert.Equal("- sections start with <!-- lang:cs -->\n- more", UpdateChangelog.Select(text, "cs"));
    }

    [Fact]
    public void Last_section_runs_to_the_end_of_the_text()
    {
        string text = Lines("<!-- lang:en -->", "- change", "<!-- lang:ua -->", "- one", "", "- two");

        Assert.Equal("- one\n\n- two", UpdateChangelog.Select(text, "ua"));
    }

    [Fact]
    public void Section_without_content_falls_back_to_English()
    {
        string text = Lines("<!-- lang:en -->", "- change", "<!-- lang:cs -->", "", "<!-- lang:de -->", "- neu");

        Assert.Equal("- change", UpdateChangelog.Select(text, "cs"));
    }

    [Fact]
    public void Byte_order_mark_does_not_hide_the_first_section()
    {
        Assert.Equal("- change", UpdateChangelog.Select("\uFEFF<!-- lang:en -->\n- change", "en"));
    }
}
