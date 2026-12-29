// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 sec 7.1 (SImp), S08 sec 4.4.3 (never imported), acceptance A21.
public class SettingsImportViewModelTests
{
    private static readonly Regex ForbiddenField = new(
        "shop|pwd|password|account|username|avatar", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void A21_Load_ListsRows_AndWritesNothingBeforeConfirm()
    {
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow("brightness", "80", "60"),
            new SettingsImportRow("rotation", "0", "90")));
        var vm = new SettingsImportViewModel(source);

        vm.Load("fake-legacy.bin");

        Assert.Equal("fake-legacy.bin", source.LastPath);
        Assert.Equal(new[] { "brightness", "rotation" }, vm.Rows.Select(r => r.Field));
        Assert.Equal("80", vm.Rows[0].Old);
        Assert.Equal("60", vm.Rows[0].New);
        Assert.All(vm.Rows, r => Assert.True(r.Include));
        Assert.Equal(0, source.ApplyCount);
    }

    [Fact]
    public async Task A21_Confirm_AppliesOnce_WithOnlyIncludedFields()
    {
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow("brightness", "80", "60"),
            new SettingsImportRow("rotation", "0", "90"),
            new SettingsImportRow("flip", "0", "2")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");

        vm.Rows[1].Include = false;
        Assert.True(vm.CanConfirm);
        await vm.ConfirmAsync();

        Assert.Equal(1, source.ApplyCount);
        Assert.Equal(new[] { "brightness", "flip" }, source.AppliedRows.Select(r => r.Field));
    }

    [Fact]
    public async Task A21_Cancel_AppliesNothing()
    {
        var source = new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");

        vm.Cancel();

        Assert.Equal(0, source.ApplyCount);
        Assert.Empty(source.AppliedRows);
    }

    [Theory]
    [InlineData("shopUserName")]
    [InlineData("shopUserPwd")]
    [InlineData("userName")]
    [InlineData("userAvatar")]
    [InlineData("Shop.Password")]
    [InlineData("ACCOUNT.token")]
    public void A21_ShopPasswordAndAccountMembers_NeverListed(string forbidden)
    {
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow(forbidden, "old", "secret"),
            new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);

        vm.Load("fake-legacy.bin");

        Assert.Single(vm.Rows);
        Assert.Equal("brightness", vm.Rows[0].Field);
        Assert.All(vm.Rows, r => Assert.DoesNotMatch(ForbiddenField, r.Field));
    }

    [Fact]
    public void A21_UnreadableFile_DisablesConfirm_WithErrorText()
    {
        var source = new FakeSettingsImportSource(new SettingsImportPreview(false, "could not import", new List<SettingsImportRow>()));
        var vm = new SettingsImportViewModel(source);

        vm.Load("fake-garbage.bin");

        Assert.False(vm.Readable);
        Assert.Contains("could not import", vm.ErrorText);
        Assert.False(vm.CanConfirm);
        Assert.Empty(vm.Rows);
    }

    private static SettingsImportPreview Readable(params SettingsImportRow[] rows) =>
        new(true, string.Empty, rows);

    private sealed class FakeSettingsImportSource : ISettingsImportSource
    {
        private readonly SettingsImportPreview _preview;

        public FakeSettingsImportSource(SettingsImportPreview preview)
        {
            _preview = preview;
        }

        public string? LastPath { get; private set; }

        public int ApplyCount { get; private set; }

        public IReadOnlyList<SettingsImportRow> AppliedRows { get; private set; } = new List<SettingsImportRow>();

        public SettingsImportPreview Preview(string path)
        {
            LastPath = path;
            return _preview;
        }

        public void Apply(IReadOnlyList<SettingsImportRow> rows)
        {
            ApplyCount++;
            AppliedRows = rows;
        }
    }
}
