// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App.ViewModels;

// S08 2.5: tray menu (fixed order Show, TurnOn, Exit, ExitOff), tooltip, live text refresh.
public interface ITrayCommands
{
    void Show();
    void TurnOnScreen();
    void Exit();
    void ExitAndTurnOff();
}

public sealed record TrayItem(string Id, string Text, bool Visible);

public sealed class TrayMenuViewModel
{
    private readonly Func<string, string> _text;
    private readonly string _version;
    private readonly ITrayCommands _cmds;
    private readonly IBalloonSink _balloons;
    private bool _screenOff;
    private IReadOnlyList<TrayItem> _items = Array.Empty<TrayItem>();
    private string _tooltip = string.Empty;

    public TrayMenuViewModel(
        Func<string, string> text,
        string version,
        ITrayCommands cmds,
        IBalloonSink balloons)
    {
        _text = text;
        _version = version;
        _cmds = cmds;
        _balloons = balloons;
        Rebuild();
    }

    public IReadOnlyList<TrayItem> Items => _items;

    public string Tooltip => _tooltip;

    public void SetScreenOff(bool off)
    {
        _screenOff = off;
        Rebuild();
    }

    public void Invoke(string id)
    {
        switch (id)
        {
            case "Tray.Show": _cmds.Show(); break;
            case "Tray.TurnOn": _cmds.TurnOnScreen(); break;
            case "Tray.Exit": _cmds.Exit(); break;
            case "Tray.ExitOff": _cmds.ExitAndTurnOff(); break;
        }
    }

    public void RefreshTexts() => Rebuild();

    public void NotifyBoot(bool connected) => _balloons.Show("boot",
        _text("tray.boot.msg").Replace("{status}", _text(connected ? "tray.boot.connected" : "tray.boot.disconnected")));

    private void Rebuild()
    {
        _tooltip = _text("tray.tooltip.label") + " " + _version;
        _items = new[]
        {
            new TrayItem("Tray.Show", _text("tray.show.label"), true),
            new TrayItem("Tray.TurnOn", _text("tray.turnon.label"), true),
            new TrayItem("Tray.Exit", _text("tray.exit.label"), true),
            new TrayItem("Tray.ExitOff", _text("tray.exitoff.label"), true),
        };
    }
}
