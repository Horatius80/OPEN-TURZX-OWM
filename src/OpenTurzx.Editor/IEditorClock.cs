// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Injected time source. Undo coalescing (ED3) reads it; tests inject a fake clock.
public interface IEditorClock
{
    DateTimeOffset UtcNow { get; }
}
