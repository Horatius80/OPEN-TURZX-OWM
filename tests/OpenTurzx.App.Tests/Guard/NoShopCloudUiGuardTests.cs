// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Guard;

// T636 (UD:48): no shop/forum/cloud/account/login UI anywhere. Static guard over UI names, declared types,
// file names, AutomationIds, visible XAML text and lang/*.json (About and menu captions come from these).
// Names are matched per identifier part, so Restore, Storage, Clouds and Cloudy stay legal.
public sealed class NoShopCloudUiGuardTests
{
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "shop", "shops", "store", "stores", "forum", "forums", "cloud", "account", "accounts", "login", "logins",
    };

    // Persistence types (never UI) may carry "Store": SettingsStore, IDeviceSettingsStore, SettingsStoreAdapter, SettingsStoreOptions.
    private static readonly Regex PersistenceType = new("Store(Adapter|Options)?$");
    private static readonly Regex TypeDeclaration = new(
        @"^[ \t]*(?:(?:public|internal|private|protected|sealed|static|abstract|partial|readonly|file|ref)\s+)*(?:record\s+(?:class\s+|struct\s+)?|class\s+|interface\s+|struct\s+|enum\s+)([A-Za-z_]\w*)",
        RegexOptions.Multiline);
    private static readonly Regex CodeUiName = new(
        "(?:SetAutomationId\\s*\\([^,\"]+,\\s*|SetName\\s*\\([^,\"]+,\\s*|\\bName\\s*=\\s*)\\$?\"([^\"]*)\"");
    private static readonly Regex Word = new(@"\b((shop|store|forum|account|login)s?|cloud)\b", RegexOptions.IgnoreCase);

    [Fact]
    public void SourceFiles_HaveNoShopCloudForumLoginUiNames()
    {
        string src = Path.Combine(FindRepoRoot(), "src");
        var files = Directory.GetFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !Path.GetRelativePath(src, f).Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj"))
            .ToList();
        Assert.Contains(files, f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(files, f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));

        var offenders = files.SelectMany(f => ScanSource(Path.GetFileName(f), File.ReadAllText(f))).ToList();

        Assert.True(offenders.Count == 0, "Forbidden UI names in src: " + string.Join(", ", offenders.Take(10)));
    }

    [Fact]
    public void LocalizationFiles_HaveNoShopCloudForumLoginKeysOrCaptions()
    {
        string[] files = Directory.GetFiles(Path.Combine(FindRepoRoot(), "lang"), "*.json");
        Assert.NotEmpty(files);

        var offenders = files.SelectMany(f => ScanLang(Path.GetFileName(f), File.ReadAllText(f))).ToList();

        Assert.True(offenders.Count == 0, "Forbidden keys/captions in lang: " + string.Join(", ", offenders.Take(10)));
    }

    [Theory]
    [InlineData("<Grid xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Name='ShopPanel'/>", "ShopPanel")]
    [InlineData("<Grid AutomationProperties.AutomationId='About.ForumLink'/>", "About.ForumLink")]
    [InlineData("<MenuItem Header='Cloud sync'/>", "Cloud sync")]
    [InlineData("<Button Content='Login'/>", "Login")]
    [InlineData("<StorePage/>", "StorePage")]
    public void Guard_DetectsPlantedXaml(string xaml, string planted)
    {
        Assert.Contains(ScanSource("Sample.xaml", xaml), o => o.EndsWith(planted, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public sealed class AccountViewModel { }", "AccountViewModel")]
    [InlineData("internal partial class StoreWindow { }", "StoreWindow")]
    [InlineData("AutomationProperties.SetAutomationId(item, \"menu_login\");", "menu_login")]
    public void Guard_DetectsPlantedCode(string code, string planted)
    {
        Assert.Contains(ScanSource("Sample.cs", code), o => o.EndsWith(planted, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{\"menu.openShop\":\"Open\"}", "menu.openShop")]
    [InlineData("{\"about\":{\"link\":\"Visit our forum\"}}", "Visit our forum")]
    public void Guard_DetectsPlantedLocalization(string json, string planted)
    {
        Assert.Contains(ScanLang("sample.json", json), o => o.EndsWith(planted, StringComparison.Ordinal));
    }

    [Fact]
    public void Guard_AllowsPersistenceRestoreStorageAndWeatherClouds()
    {
        Assert.Empty(ScanSource("SettingsStore.cs",
            "public interface IDeviceSettingsStore { }\npublic sealed class SettingsStoreAdapter { }\nclass WeatherStorage { }"));
        Assert.Empty(ScanSource("Sample.xaml",
            "<StackPanel><Button Name='RestoreButton' Content='Restore'/><TextBlock Text='Cloudy, few clouds'/></StackPanel>"));
        Assert.Empty(ScanLang("sample.json", "{\"backup.restore\":\"Restore\",\"weather.cloudy\":\"Partly cloudy\"}"));
    }

    private static IEnumerable<string> ScanSource(string fileName, string content)
    {
        var names = new List<string>();
        var captions = new List<string>();
        string stem = fileName.Split('.')[0];
        bool xaml = fileName.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
        if (xaml)
        {
            names.Add(stem);
            foreach (XElement element in XDocument.Parse(content).Descendants())
            {
                names.Add(element.Name.LocalName.Split('.').Last());
                foreach (XAttribute a in element.Attributes())
                {
                    string attribute = a.Name.LocalName.Split('.').Last();
                    if (attribute is "Name" or "Class" or "Key" or "AutomationId") names.Add(a.Value);
                    else if (attribute is "Content" or "Header" or "Text" or "Title" or "ToolTip" && !a.Value.StartsWith('{')) captions.Add(a.Value);
                }
            }
        }
        else
        {
            if (!PersistenceType.IsMatch(stem)) names.Add(stem);
            names.AddRange(TypeDeclaration.Matches(content).Select(m => m.Groups[1].Value).Where(n => !PersistenceType.IsMatch(n)));
            names.AddRange(CodeUiName.Matches(content).Select(m => m.Groups[1].Value));
        }

        return names.Where(HasForbiddenPart).Concat(captions.Where(c => Word.IsMatch(c)))
            .Select(n => fileName + " -> " + n);
    }

    private static IEnumerable<string> ScanLang(string fileName, string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var found = new List<string>();
        Walk(document.RootElement);
        return found.Select(n => fileName + " -> " + n);

        void Walk(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (HasForbiddenPart(property.Name)) found.Add(property.Name);
                    Walk(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray()) Walk(item);
            }
            else if (element.ValueKind == JsonValueKind.String && Word.IsMatch(element.GetString()!))
            {
                found.Add(element.GetString()!);
            }
        }
    }

    // "menu.openShop" / "About_ForumLink" / "StorePage" -> camel-case and separator parts.
    private static bool HasForbiddenPart(string name) =>
        Regex.Matches(name, "[A-Z]+(?![a-z])|[A-Z]?[a-z]+").Any(m => Forbidden.Contains(m.Value));

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")) && Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }
}
