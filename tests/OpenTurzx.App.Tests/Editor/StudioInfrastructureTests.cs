// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 sec 3 (group A copy) + task P2: src\OpenTurzx.App\Editor\Infrastructure\*.cs and Editor\CanvasHost.cs
// are the owner-attested copy of the Theme Studio helpers. Gate: files exist, SPDX header on every
// .cs/.xaml, no vendor strings, types load by reflection, converters survive a null input.
// File-system and reflection only: no window, no pixels, no input.
public class StudioInfrastructureTests
{
    private const string SpdxTag = "SPDX-License-Identifier: GPL-3.0-or-later";
    private static readonly string[] AllowedNamespaces = { "OpenTurzx.App.Editor", "OpenTurzx.App.Editor.Infrastructure" };
    private static readonly string[] BannedStrings = { "UsbMonitorL", "TURZX.exe", "ThemeStudio" };

    public static IEnumerable<object[]> ExpectedFiles() => new[]
    {
        new object[] { @"Infrastructure\ObservableObject.cs" },
        new object[] { @"Infrastructure\Converters.cs" },
        new object[] { @"Infrastructure\DialogHelper.cs" },
        new object[] { @"Infrastructure\EditBoxBehavior.cs" },
        new object[] { @"Infrastructure\LiveEditBehavior.cs" },
        new object[] { @"Infrastructure\MenuAttach.cs" },
        new object[] { @"Infrastructure\TbContent.cs" },
        new object[] { @"Infrastructure\ColorSettings.cs" },
        new object[] { @"CanvasHost.cs" },
    };

    public static IEnumerable<object[]> ExpectedTypes() => new[]
    {
        new object[] { "ObservableObject" },
        new object[] { "DialogHelper" },
        new object[] { "EditBoxBehavior" },
        new object[] { "LiveEditBehavior" },
        new object[] { "MenuAttach" },
        new object[] { "TbContent" },
        new object[] { "ColorSettings" },
        new object[] { "CanvasHost" },
    };

    [Theory]
    [MemberData(nameof(ExpectedFiles))]
    public void Group_A_file_exists_under_Editor(string relativePath)
    {
        var full = Path.Combine(EditorDir(), relativePath);
        Assert.True(File.Exists(full), $"missing group A file: {full}");
    }

    [Fact]
    public void Every_cs_and_xaml_under_Editor_has_GPL3_SPDX_header()
    {
        var files = EditorFiles().Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                                          || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(files);

        var missing = files
            .Where(f => !File.ReadLines(f).Take(5).Any(line => line.Contains(SpdxTag, StringComparison.Ordinal)))
            .Select(RelativeToEditor)
            .ToList();
        Assert.True(missing.Count == 0, "missing SPDX GPL-3.0-or-later header: " + string.Join(", ", missing));
    }

    [Fact]
    public void No_file_under_Editor_contains_banned_vendor_strings()
    {
        var files = EditorFiles().ToList();
        Assert.NotEmpty(files);

        var hits = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var banned in BannedStrings)
            {
                if (text.Contains(banned, StringComparison.Ordinal))
                {
                    hits.Add($"{RelativeToEditor(file)} contains '{banned}'");
                }
            }
        }
        Assert.True(hits.Count == 0, string.Join("; ", hits));
    }

    [Theory]
    [MemberData(nameof(ExpectedTypes))]
    public void Infrastructure_type_loads_by_reflection_in_Editor_namespace(string typeName)
    {
        var types = SafeGetTypes(typeof(OpenTurzx.App.AppBootstrap).Assembly)
            .Where(t => t.Name == typeName && AllowedNamespaces.Contains(t.Namespace, StringComparer.Ordinal))
            .ToList();
        Assert.True(types.Count > 0,
            $"type '{typeName}' not found in namespace {string.Join(" or ", AllowedNamespaces)}");
    }

    [Fact]
    public void Every_public_IValueConverter_in_Editor_round_trips_null_without_throwing()
    {
        var converters = SafeGetTypes(typeof(OpenTurzx.App.AppBootstrap).Assembly)
            .Where(t => t.IsClass && t.IsPublic && !t.IsAbstract
                        && AllowedNamespaces.Contains(t.Namespace, StringComparer.Ordinal)
                        && typeof(IValueConverter).IsAssignableFrom(t))
            .ToList();
        Assert.True(converters.Count > 0,
            "no public IValueConverter found in namespace OpenTurzx.App.Editor(.Infrastructure)");

        var failures = new List<string>();
        foreach (var type in converters)
        {
            IValueConverter? converter;
            try
            {
                converter = Activator.CreateInstance(type) as IValueConverter;
            }
            catch (Exception e)
            {
                failures.Add($"{type.Name}: cannot construct ({e.GetType().Name})");
                continue;
            }
            if (converter is null)
            {
                failures.Add($"{type.Name}: no parameterless constructor");
                continue;
            }

            try
            {
                converter.Convert(null, typeof(object), null, CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                failures.Add($"{type.Name}.Convert(null) threw {e.GetType().Name}");
            }

            try
            {
                converter.ConvertBack(null, typeof(object), null, CultureInfo.InvariantCulture);
            }
            catch (NotSupportedException)
            {
                // one-way converter: NotSupportedException is the documented contract
            }
            catch (Exception e)
            {
                failures.Add($"{type.Name}.ConvertBack(null) threw {e.GetType().Name}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    private static string EditorDir()
    {
        return Path.Combine(RepoRoot(), "src", "OpenTurzx.App", "Editor");
    }

    private static string RelativeToEditor(string file)
    {
        return Path.GetRelativePath(EditorDir(), file);
    }

    private static List<string> EditorFiles()
    {
        var dir = EditorDir();
        Assert.True(Directory.Exists(dir), $"Editor folder missing: {dir}");
        return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(seg => seg is "bin" or "obj"))
            .ToList();
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.Where(t => t is not null).Select(t => t!);
        }
    }

    // Walks up from the test binaries until OpenTurzx.sln is found (same pattern as ReleaseFixture).
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
