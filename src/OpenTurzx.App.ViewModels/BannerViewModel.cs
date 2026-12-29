// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App.ViewModels;

// S09 2.5 / 4.6: background-event banners (Banner.<kind>) and optional non-activating tray balloons.
public interface IBalloonSink
{
    void Show(string kind, string text);
}

public sealed record BannerItem(string Kind, string TextKey, string? Detail);

public sealed class BannerViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly TimeSpan BalloonInterval = TimeSpan.FromSeconds(30);

    private static readonly System.Text.RegularExpressions.Regex Secret = new(
        @"(?i)\b[\w.-]*(?:key|token|secret|password|pwd)[\w.-]*\s*[=:]\s*\S+|\b[0-9a-f]{32,}\b|[A-Za-z0-9+/_-]{32,}={0,2}",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex AbsPath = new(
        @"(?:[A-Za-z]:[\/]|\\)[^\s""'<>|]*",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private readonly IBalloonSink _sink;
    private readonly Func<DateTimeOffset> _clock;
    private readonly System.Collections.ObjectModel.ObservableCollection<BannerItem> _banners = new();
    private readonly Dictionary<string, DateTimeOffset> _lastBalloon = new(StringComparer.Ordinal);

    public BannerViewModel(IBalloonSink sink, Func<DateTimeOffset> clock)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<BannerItem> Banners => _banners;

    public void Post(string kind, string textKey, string? detail)
    {
        var item = new BannerItem(kind, textKey, detail);
        var idx = IndexOf(kind);
        if (idx >= 0) _banners[idx] = item; else _banners.Add(item);
        PropertyChanged?.Invoke(this, new(nameof(Banners)));

        var now = _clock();
        if (_lastBalloon.TryGetValue(kind, out var last) && now - last < BalloonInterval) return;
        _lastBalloon[kind] = now;
        var text = string.IsNullOrWhiteSpace(detail) ? textKey : textKey + ": " + Redact(detail);
        _sink.Show(kind, text);
    }

    public void Dismiss(string kind)
    {
        var idx = IndexOf(kind);
        if (idx < 0) return;
        _banners.RemoveAt(idx);
        PropertyChanged?.Invoke(this, new(nameof(Banners)));
    }

    private int IndexOf(string kind)
    {
        for (var i = 0; i < _banners.Count; i++)
            if (string.Equals(_banners[i].Kind, kind, StringComparison.Ordinal)) return i;
        return -1;
    }

    private static string Redact(string s) =>
        Secret.Replace(AbsPath.Replace(s, "[path]"), "[redacted]");
}
