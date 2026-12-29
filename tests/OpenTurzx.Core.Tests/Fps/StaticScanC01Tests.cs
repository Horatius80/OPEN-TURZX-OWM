// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 7.1 C01 static scan (mandatory, normal suite).
// Product assemblies: metadata (P/Invoke ImplMap, member refs, assembly and module refs).
// Product text: src *.cs / *.csproj / *.props / *.targets (bin and obj excluded); root *.props / *.targets.
// Test projects are excluded. Seeded negative fixtures must be detected before the product scan counts as proof.
public sealed class StaticScanC01Tests
{
    // Banned API names: P/Invoke entry names, member refs (metadata, A/W suffix allowed) and source text (case-insensitive).
    private static readonly string[] BannedApis =
    {
        "ReadProcessMemory", "WriteProcessMemory", "VirtualAllocEx", "VirtualProtectEx", "VirtualQueryEx",
        "CreateRemoteThread", "NtCreateThreadEx", "QueueUserAPC", "NtReadVirtualMemory", "NtWriteVirtualMemory",
        "SetWindowsHookEx", "DebugActiveProcess", "MiniDumpWriteDump", "SetThreadContext",
    };

    // S13 7.1 DeviceIoControl rule, narrowed by CEO ruling: banned only in FPS provider code, i.e. types in a namespace
    // ending in ".Fps" (OpenTurzx.Core.Fps) and FPS/ETW source files. Product I/O adapters (e.g. S01 USB/HID) may use it.
    private const string FpsOnlyApi = "DeviceIoControl";

    // Banned hooking-library and overlay tokens (package, DLL, assembly and source). "RTSS" also covers RTSSSharedMemory and RTSSHooks.
    private static readonly string[] BannedLibraries = { "MinHook", "Detours", "EasyHook", "RTSS", "RivaTuner" };

    // S13 7.1 allow-list for MemoryMappedFile.OpenExisting names. Empty: each future entry needs a written reason here.
    private static readonly string[] OpenExistingAllowList = Array.Empty<string>();

    // S43/S13 NEVER list: Process.MainModule opens a handle with broader access; product source must not use it.
    private const string MainModuleToken = "MainModule";

    // Files allowed to use MainModule. Empty since T327: no product source may use it.
    private static readonly string[] MainModuleAllowList = Array.Empty<string>();

    // OpenProcess: only the literal PROCESS_QUERY_LIMITED_INFORMATION (0x1000) is allowed as first (access mask) argument.
    private const string AllowedOpenProcessMask = "0x1000";

    private static readonly Regex BannedTokenRx = new(
        string.Join("|", BannedApis.Concat(BannedLibraries).Select(Regex.Escape)),
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string OpenProcessApi = "OpenProcess";

    // Import whose EntryPoint maps to OpenProcess: group 1 is the C# method name (the alias that call sites use).
    private static readonly Regex OpenProcessAliasDeclRx = new(
        @"\[[^\]]*EntryPoint\s*=\s*""OpenProcess""[^\]]*\](?:\s*\[[^\]]*\])*\s*(?:(?:public|internal|private|protected|static|extern|partial|unsafe|new)\s+)*[\w.<>\[\],?]+\s+(\w+)\s*\(",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    // Declaration line (P/Invoke or partial signature ending in ';'): a declaration, not a call site.
    private static readonly Regex DeclarationLineRx = new(
        @"\b(?:(?:public|internal|private|protected|static|extern|partial|unsafe|new)\s+)+[\w.<>\[\],?]+\s+\w+\s*\(.*\)\s*;\s*$",
        RegexOptions.CultureInvariant);

    // Seeded negative fixture: this test assembly declares a P/Invoke of a banned API. The metadata scan must flag it.
    private static class SeededBannedImport
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, IntPtr nSize, out IntPtr lpNumberOfBytesRead);

        // Narrowed DeviceIoControl rule: this fixture lives in namespace OpenTurzx.Core.Tests.Fps (ends in .Fps), so it must be flagged.
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);
    }

    [Fact]
    public void Seeded_negative_fixtures_are_detected_by_metadata_source_and_file_checks()
    {
        var seeded = ScanMetadata(typeof(StaticScanC01Tests).Assembly.Location);
        Assert.NotEmpty(seeded);
        Assert.Contains(seeded, f => f.Contains("ReadProcessMemory", StringComparison.Ordinal));
        // Narrowed rule still fires: DeviceIoControl P/Invoke declared in a .Fps namespace type.
        Assert.Contains(seeded, f => f.Contains("DeviceIoControl", StringComparison.Ordinal));
        Assert.True(IsFpsScope("OpenTurzx.Core.Fps"));
        Assert.True(IsFpsScope("OpenTurzx.Core.Tests.Fps"));
        Assert.False(IsFpsScope("OpenTurzx.Core.Usb"));
        Assert.NotEmpty(ScanFpsSource("seed-fps", "var ok = DeviceIoControl(h, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out n, IntPtr.Zero);"));
        Assert.Empty(ScanSourceText("seed-usb-ok", "var ok = DeviceIoControl(h, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out n, IntPtr.Zero);"));

        Assert.NotEmpty(ScanSourceText("seed", "var h = OpenProcess(0x1F0FFF, false, pid);"));
        Assert.NotEmpty(ScanSourceText("seed", "ReadProcessMemory(h, p, b, n, out r);"));
        Assert.NotEmpty(ScanSourceText("seed", "var m = MemoryMappedFile.OpenExisting(\"Foo\");"));
        Assert.Empty(ScanSourceText("seed-ok", "var h = OpenProcess(0x1000, false, pid);"));
        Assert.NotEmpty(ScanSourceText("seed-mainmodule", "var f = p.MainModule?.FileName;"));
        Assert.Empty(MainModuleAllowList);

        Assert.True(IsBannedLibrary("MinHook.x64.dll"));
        Assert.True(IsDriverOrHookFile("fps-provider.sys"));
        Assert.False(IsDriverOrHookFile("OpenTurzx.Core.dll"));
    }

    private const string OpenProcessAliasDecl =
        "[LibraryImport(\"kernel32.dll\", EntryPoint = \"OpenProcess\", SetLastError = true)]\n"
        + "internal static partial IntPtr OpenProcessImport(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);\n";

    // S13 RED seed: an alias renamed via EntryPoint = "OpenProcess" must be treated as OpenProcess at its call sites.
    [Fact]
    public void OpenProcess_alias_call_with_non_literal_mask_is_flagged()
    {
        Assert.NotEmpty(ScanSourceText("seed-alias-bad", OpenProcessAliasDecl + "var h = OpenProcessImport(0x1F0FFF, false, pid);"));
    }

    // S13 RED seed: same alias with the literal 0x1000 mask must not be flagged.
    [Fact]
    public void OpenProcess_alias_call_with_literal_0x1000_is_not_flagged()
    {
        Assert.Empty(ScanSourceText("seed-alias-ok", OpenProcessAliasDecl + "var h = OpenProcessImport(0x1000, false, pid);"));
    }

    // S13 RED seed: P/Invoke declaration lines (partial or extern signatures) are not call sites and must not be flagged.
    [Fact]
    public void OpenProcess_declaration_lines_are_not_flagged()
    {
        Assert.Empty(ScanSourceText("seed-decl-partial", "    internal static partial IntPtr OpenProcess(uint access, bool inherit, uint pid);"));
        Assert.Empty(ScanSourceText("seed-decl-extern", "    internal static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);"));
    }

    // Alias declared in one file, called in another: the cross-file alias set must reach the call site.
    [Fact]
    public void OpenProcess_alias_declared_in_another_file_is_flagged()
    {
        var alias = new[] { "OpenProcessImport" };
        Assert.NotEmpty(ScanSourceText("seed-caller", "var h = OpenProcessImport(0x1F0FFF, false, pid);", alias));
        Assert.Empty(ScanSourceText("seed-caller-ok", "var h = OpenProcessImport(0x1000, false, pid);", alias));
    }

    [Fact]
    public void Product_assemblies_have_no_banned_imports_or_references()
    {
        var root = RepoRoot();
        var assemblies = ProductAssemblies(root).ToList();
        Assert.Contains(assemblies, a => Path.GetFileName(a) == "OpenTurzx.Core.dll");

        var findings = assemblies.SelectMany(ScanMetadata).ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void Product_source_text_has_no_banned_apis_masks_or_libraries()
    {
        var root = RepoRoot();
        var files = ProductSourceFiles(root).ToList();
        Assert.NotEmpty(files);
        var texts = files.ToDictionary(f => f, File.ReadAllText);
        // Aliases are collected across all product sources, so a call in one file to an alias declared in another is scanned.
        var aliases = texts.Values.SelectMany(CollectOpenProcessAliases).ToList();

        var findings = files
            .SelectMany(f =>
            {
                var text = texts[f];
                var rel = Path.GetRelativePath(root, f);
                var hits = ScanSourceText(rel, text, aliases);
                if (IsFpsSourceFile(rel, text))
                {
                    hits.AddRange(ScanFpsSource(rel, text));
                }

                return hits;
            })
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void Product_output_has_no_driver_file_or_hooking_library_file()
    {
        var root = RepoRoot();
        var files = ProductBinFiles(root).ToList();
        Assert.NotEmpty(files);

        var bad = files.Where(IsDriverOrHookFile).ToList();
        Assert.Empty(bad);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static bool IsBannedApi(string symbol) =>
        BannedApis.Any(b => string.Equals(symbol, b, StringComparison.Ordinal)
            || (symbol.Length == b.Length + 1
                && (symbol[^1] == 'A' || symbol[^1] == 'W')
                && symbol.StartsWith(b, StringComparison.Ordinal)));

    // FPS-scope namespace rule: OpenTurzx.Core.Fps, OpenTurzx.Core.Tests.Fps, any namespace whose last segment is Fps.
    private static bool IsFpsScope(string? ns) =>
        ns != null && (ns == "Fps" || ns.EndsWith(".Fps", StringComparison.Ordinal));

    private static bool IsFpsOnlyApi(string symbol) =>
        string.Equals(symbol, FpsOnlyApi, StringComparison.Ordinal)
        || (symbol.Length == FpsOnlyApi.Length + 1
            && (symbol[^1] == 'A' || symbol[^1] == 'W')
            && symbol.StartsWith(FpsOnlyApi, StringComparison.Ordinal));

    // FPS source file: path segment or file name mentions Fps/Etw, or the text declares a namespace ending .Fps.
    private static bool IsFpsSourceFile(string relative, string text) =>
        relative.Contains("Fps", StringComparison.OrdinalIgnoreCase)
        || relative.Contains("Etw", StringComparison.OrdinalIgnoreCase)
        || Regex.IsMatch(text, @"^\s*namespace\s+[\w.]*\.Fps\b", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static List<string> ScanFpsSource(string origin, string text)
    {
        var findings = new List<string>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (Regex.IsMatch(lines[i], $@"\b{Regex.Escape(FpsOnlyApi)}[AW]?\b", RegexOptions.CultureInvariant))
            {
                findings.Add($"{origin}:{i + 1} FPS-scope banned token '{FpsOnlyApi}'");
            }
        }

        return findings;
    }

    private static string? TypeNamespace(MetadataReader md, TypeDefinitionHandle handle)
    {
        var td = md.GetTypeDefinition(handle);
        while (!td.GetDeclaringType().IsNil)
        {
            td = md.GetTypeDefinition(td.GetDeclaringType());
        }

        return td.Namespace.IsNil ? string.Empty : md.GetString(td.Namespace);
    }

    private static bool IsBannedLibrary(string name) =>
        BannedLibraries.Any(l => name.Contains(l, StringComparison.OrdinalIgnoreCase));

    private static bool IsDriverOrHookFile(string path) =>
        string.Equals(Path.GetExtension(path), ".sys", StringComparison.OrdinalIgnoreCase)
        || IsBannedLibrary(Path.GetFileName(path));

    private static List<string> ScanMetadata(string path)
    {
        var findings = new List<string>();
        var name = Path.GetFileName(path);
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();

        // Methods declared in FPS-scope types (namespace ending .Fps). Only these may not use FpsOnlyApi.
        var fpsMethods = new HashSet<MethodDefinitionHandle>();
        foreach (var typeHandle in md.TypeDefinitions)
        {
            var typeDef = md.GetTypeDefinition(typeHandle);
            if (IsFpsScope(TypeNamespace(md, typeHandle)))
            {
                foreach (var mh in typeDef.GetMethods())
                {
                    fpsMethods.Add(mh);
                }
            }
        }

        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            var import = method.GetImport();
            if (import.Module.IsNil)
            {
                continue;
            }

            var entry = import.Name.IsNil ? md.GetString(method.Name) : md.GetString(import.Name);
            var dll = md.GetString(md.GetModuleReference(import.Module).Name);
            if (IsBannedApi(entry))
            {
                findings.Add($"{name}: P/Invoke {dll}!{entry}");
            }

            if (fpsMethods.Contains(handle) && IsFpsOnlyApi(entry))
            {
                findings.Add($"{name}: FPS-scope P/Invoke {dll}!{entry}");
            }

            if (IsBannedLibrary(dll))
            {
                findings.Add($"{name}: P/Invoke library {dll}");
            }
        }

        // FPS-scope IL: any call/callvirt/newobj token resolving to FpsOnlyApi (member ref or in-assembly method) is a finding.
        // Byte-level scan at every offset: a superset of aligned opcodes, so it fails closed.
        foreach (var handle in fpsMethods)
        {
            var method = md.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
            {
                continue;
            }

            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? Array.Empty<byte>();
            for (var i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] is not (0x28 or 0x6F or 0x73))
                {
                    continue;
                }

                var token = BitConverter.ToInt32(il, i + 1);
                var table = (uint)token >> 24;
                var row = token & 0xFFFFFF;
                if (row == 0)
                {
                    continue;
                }

                string? target = null;
                if (table == 0x0A && row <= md.GetTableRowCount(TableIndex.MemberRef))
                {
                    target = md.GetString(md.GetMemberReference(MetadataTokens.MemberReferenceHandle(row)).Name);
                }
                else if (table == 0x06 && row <= md.GetTableRowCount(TableIndex.MethodDef))
                {
                    target = md.GetString(md.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row)).Name);
                }

                if (target != null && IsFpsOnlyApi(target))
                {
                    findings.Add($"{name}: FPS-scope IL calls {target} (token 0x{token:X8})");
                }
            }
        }

        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetString(md.GetMemberReference(handle).Name);
            if (IsBannedApi(member))
            {
                findings.Add($"{name}: member ref {member}");
            }
        }

        foreach (var handle in md.AssemblyReferences)
        {
            var refName = md.GetString(md.GetAssemblyReference(handle).Name);
            if (IsBannedLibrary(refName))
            {
                findings.Add($"{name}: assembly ref {refName}");
            }
        }

        for (var row = 1; row <= md.GetTableRowCount(TableIndex.ModuleRef); row++)
        {
            var handle = MetadataTokens.ModuleReferenceHandle(row);
            var modName = md.GetString(md.GetModuleReference(handle).Name);
            if (IsBannedLibrary(modName))
            {
                findings.Add($"{name}: module ref {modName}");
            }
        }

        return findings;
    }

    // OpenProcess name plus every alias declared with EntryPoint = "OpenProcess" in this text and in extraAliases (other product files).
    private static HashSet<string> CollectOpenProcessAliases(string text)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { OpenProcessApi };
        foreach (Match m in OpenProcessAliasDeclRx.Matches(text))
        {
            names.Add(m.Groups[1].Value);
        }

        return names;
    }

    private static List<string> ScanSourceText(string origin, string text, IEnumerable<string>? extraAliases = null)
    {
        var findings = new List<string>();
        var lines = text.Split('\n');
        var aliases = CollectOpenProcessAliases(text);
        if (extraAliases != null)
        {
            aliases.UnionWith(extraAliases);
        }

        var callRx = new Regex(
            @"\b(" + string.Join("|", aliases.Select(Regex.Escape)) + @")\s*\(([^)]*)\)",
            RegexOptions.CultureInvariant);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            foreach (Match m in BannedTokenRx.Matches(line))
            {
                findings.Add($"{origin}:{i + 1} banned token '{m.Value}'");
            }

            if (line.Contains(MainModuleToken, StringComparison.Ordinal)
                && !MainModuleAllowList.Contains(origin.Replace('\\', '/')))
            {
                findings.Add($"{origin}:{i + 1} banned token '{MainModuleToken}'");
            }

            // Declaration lines are not call sites; OpenExisting and banned-token checks still run below.
            foreach (Match open in DeclarationLineRx.IsMatch(line) ? Array.Empty<Match>() : callRx.Matches(line).Cast<Match>())
            {
                var mask = open.Groups[2].Value.Split(',')[0].Trim();
                if (mask != AllowedOpenProcessMask)
                {
                    findings.Add($"{origin}:{i + 1} {open.Groups[1].Value} access mask '{mask}' is not literal 0x1000");
                }
            }

            const string openExisting = "OpenExisting(";
            var idx = line.IndexOf(openExisting, StringComparison.Ordinal);
            if (idx >= 0)
            {
                var literal = Regex.Match(line.Substring(idx + openExisting.Length).TrimStart(), "^\"([^\"]*)\"");
                if (!literal.Success || !OpenExistingAllowList.Contains(literal.Groups[1].Value))
                {
                    findings.Add($"{origin}:{i + 1} MemoryMappedFile.OpenExisting outside allow-list");
                }
            }
        }

        return findings;
    }

    private static IEnumerable<string> ProductSourceFiles(string root)
    {
        var src = Path.Combine(root, "src");
        var candidates = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".targets", StringComparison.OrdinalIgnoreCase))
            .Where(f => !IsBuildOutput(Path.GetRelativePath(src, f)));
        var rootProps = Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".targets", StringComparison.OrdinalIgnoreCase));
        return candidates.Concat(rootProps);
    }

    private static bool IsBuildOutput(string relative) =>
        relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj");

    private static IEnumerable<string> ProductBinDirs(string root)
    {
        var src = Path.Combine(root, "src");
        foreach (var proj in Directory.GetDirectories(src))
        {
            var bin = Path.Combine(proj, "bin");
            if (Directory.Exists(bin))
            {
                yield return bin;
            }
        }
    }

    private static IEnumerable<string> ProductBinFiles(string root) =>
        ProductBinDirs(root).SelectMany(b => Directory.EnumerateFiles(b, "*.*", SearchOption.AllDirectories));

    private static IEnumerable<string> ProductAssemblies(string root)
    {
        var dirs = ProductBinDirs(root).ToList();
        dirs.Add(AppContext.BaseDirectory);
        return dirs
            .SelectMany(d => Directory.EnumerateFiles(d, "OpenTurzx*.dll", SearchOption.AllDirectories))
            .Where(f => !Path.GetFileName(f).Contains(".Tests", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
