// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using System.Windows;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Views;

public partial class SplashWindow : Window
{
    private const double ProgressTrackWidth = 328;

    private readonly StartupProgress _progress;

    public SplashWindow(StartupProgress progress, Func<string, string> loc, int storedStep = 2, string language = "auto")
    {
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(loc);
        // The splash runs on its own thread while the app thread may rewrite its resources: lookups must not reach them.
        InheritanceBehavior = InheritanceBehavior.SkipToThemeNext;
        InitializeComponent();
        var fontBase = new Uri("pack://application:,,,/OpenTURZX;component/App.xaml");
        Resources["TitleFont"] = new FontFamily(fontBase, "./Assets/Fonts/#Audiowide");
        Resources["BodyFontRegular"] = new FontFamily(fontBase, "./Assets/Fonts/#RobotoCondensed Book, ./Assets/Fonts/#Noto Sans CJK SC");
        OpenTurzx.App.Shell.FontWeightManager.Apply(OpenTurzx.App.Shell.FontWeightManager.EffectiveStep(storedStep, language), Resources);
        Title = loc("app.title");
        CpuChipText.Text = "42 %";
        TempChipText.Text = "21°";
        BrandText.Text = "TURZX";
        OpenText.Text = "Open";
        OwmText.Text = "OWM";
        VersionText.Text = "v" + AppVersion();

        _progress = progress;
        _progress.Changed += OnProgressChanged;
        Closed += (_, _) => _progress.Changed -= OnProgressChanged;
        ShowProgress();
    }

    // Changed may come from a pool thread: queue the update, never wait for the UI thread.
    private void OnProgressChanged() => Dispatcher.BeginInvoke(ShowProgress);

    private void ShowProgress()
    {
        CategoryText.Text = _progress.Category;
        StepText.Text = _progress.Step;
        ProgressFill.Width = ProgressTrackWidth * _progress.Fraction;
    }

    private static string AppVersion()
    {
        var assembly = typeof(SplashWindow).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = !string.IsNullOrWhiteSpace(info) ? info : assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }
}
