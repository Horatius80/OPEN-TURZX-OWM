// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace OpenTurzx.App.Shell;

// S09 sec 2.2 / TH1.
public enum ThemeMode
{
    Light,
    Dark,
    HighContrast,
}

// OS seam: AppsUseLightTheme and HighContrast are read from the OS; Changed is raised on preference change.
public interface IOsThemeSource
{
    bool AppsUseLightTheme { get; }

    bool HighContrast { get; }

    event EventHandler? Changed;
}

public static class ThemeResolver
{
    public static ThemeMode Resolve(string uiTheme, IOsThemeSource os)
    {
        if (os.HighContrast)
        {
            return ThemeMode.HighContrast;
        }

        return uiTheme switch
        {
            "dark" => ThemeMode.Dark,
            "light" => ThemeMode.Light,
            _ => os.AppsUseLightTheme ? ThemeMode.Light : ThemeMode.Dark,
        };
    }
}

// Windows implementation: HKCU Personalize\AppsUseLightTheme (missing/unreadable = light), SystemParameters.HighContrast.
public sealed class WindowsOsThemeSource : IOsThemeSource, IDisposable
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public WindowsOsThemeSource() => SystemEvents.UserPreferenceChanged += OnPrefChanged;

    public event EventHandler? Changed;

    public bool AppsUseLightTheme
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
                return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    public bool HighContrast
    {
        get
        {
            try
            {
                return SystemParameters.HighContrast;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPrefChanged;

    private void OnPrefChanged(object sender, UserPreferenceChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}

// Fixed OS answer for test mode (no registry reads).
public sealed class FixedOsThemeSource : IOsThemeSource
{
    public bool AppsUseLightTheme { get; init; } = true;

    public bool HighContrast { get; init; }

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

public static class ThemeManager
{
    private const string CommonUri = "/OpenTURZX;component/Themes/Common.xaml";
    private const string PaletteMarker = "Brush.Window.Bg";
    private const string CommonMarker = "Theme.Common.Marker";
    private const string StudioMarker = "Studio.Bg";
    private const string StudioStylesMarker = "CmdButton";

    // Swaps the single merged palette dictionary in target; Common styles are merged once. HighContrast removes both.
    public static void Apply(ThemeMode mode, ResourceDictionary target)
    {
        var merged = target.MergedDictionaries;
        var old = merged.Where(d => d.Contains(PaletteMarker) || d.Contains(StudioMarker)
            || (mode == ThemeMode.HighContrast && d.Contains(CommonMarker))).ToList();

        if (mode == ThemeMode.HighContrast)
        {
            merged.Add(new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/StudioHighContrast.xaml", UriKind.Relative) });
        }
        else
        {
            if (!merged.Any(d => d.Contains(CommonMarker)))
            {
                merged.Add(new ResourceDictionary { Source = new Uri(CommonUri, UriKind.Relative) });
            }

            var file = mode == ThemeMode.Dark ? "Dark" : "Light";
            merged.Add(new ResourceDictionary { Source = new Uri($"/OpenTURZX;component/Themes/{file}.xaml", UriKind.Relative) });
            merged.Add(new ResourceDictionary { Source = new Uri($"/OpenTURZX;component/Themes/Studio{file}.xaml", UriKind.Relative) });
        }

        foreach (var d in old)
        {
            merged.Remove(d);
        }
        MoveStudioStylesLast(merged);
    }

    // S15: editor-scoped Studio styles must win over the app Controls implicit styles merged by Common.
    private static void MoveStudioStylesLast(System.Collections.ObjectModel.Collection<ResourceDictionary> merged)
    {
        for (var i = 0; i < merged.Count - 1; i++)
        {
            if (merged[i].Contains(StudioStylesMarker))
            {
                var d = merged[i];
                merged.RemoveAt(i);
                merged.Add(d);
                return;
            }
        }
    }

    // Best-effort immersive dark title bar; any failure is ignored.
    public static void ApplyTitleBar(Window window, ThemeMode mode)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var on = mode == ThemeMode.Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
        }
        catch (Exception)
        {
            // ignored by design
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

// Applies the resolved palette to Application/window resources at start and on OS change.
public sealed class ThemeController
{
    private readonly IOsThemeSource _os;
    private readonly Func<string> _uiTheme;
    private readonly ResourceDictionary _target;
    private readonly List<Window> _windows = new();
    private bool _hasApplied;

    public ThemeController(IOsThemeSource os, Func<string> uiTheme, ResourceDictionary target)
    {
        _os = os;
        _uiTheme = uiTheme;
        _target = target;
        _os.Changed += (_, _) => Dispatch();
        Reapply();
    }

    public ThemeMode Current { get; private set; }

    public void Track(Window w)
    {
        _windows.Add(w);
        w.Closed += (_, _) => _windows.Remove(w);
        w.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(w, Current);
        ThemeManager.ApplyTitleBar(w, Current);
    }

    // Call after ui.theme changes.
    public void Reapply()
    {
        var prev = Current;
        var next = ThemeResolver.Resolve(_uiTheme(), _os);
        var crossfade = _hasApplied
            && OpenTurzx.App.Motion.UiMotion.Enabled
            && prev != next
            && prev != ThemeMode.HighContrast
            && next != ThemeMode.HighContrast;

        List<OpenTurzx.App.Motion.ThemeCrossfade.Pending>? captured = null;
        if (crossfade)
        {
            captured = OpenTurzx.App.Motion.ThemeCrossfade.Capture(_windows);
        }

        Current = next;
        _hasApplied = true;
        ThemeManager.Apply(Current, _target);
        foreach (var w in _windows)
        {
            ThemeManager.ApplyTitleBar(w, Current);
        }

        if (captured is { Count: > 0 })
        {
            OpenTurzx.App.Motion.ThemeCrossfade.Start(captured);
        }
    }

    private void Dispatch()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess())
        {
            Reapply();
        }
        else
        {
            d.BeginInvoke(new Action(Reapply));
        }
    }
}
