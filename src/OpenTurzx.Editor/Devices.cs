// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Device resolution list (S02 sec 1 / S03 2.1; E34).
public static class DeviceResolutions
{
    private static readonly (int Width, int Height)[] Sizes = { (960, 320), (1920, 480), (480, 1920) };

    // Known device canvas sizes, in list order.
    public static IReadOnlyList<(int Width, int Height)> Known => Sizes;

    // One undoable command that sets the canvas to Known[index]. Null when index is out of range.
    public static IEditorCommand? CanvasCommand(int index) =>
        index < 0 || index >= Sizes.Length ? null : new SetCanvasCommand(Sizes[index].Width, Sizes[index].Height);
}
