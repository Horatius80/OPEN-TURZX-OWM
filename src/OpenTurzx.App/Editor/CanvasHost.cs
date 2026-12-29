// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace OpenTurzx.App.Editor
{
    /// <summary>Canvas viewport grid that is visible to UI Automation (Pane with BoundingRectangle) for QA harnesses.</summary>
    public sealed class CanvasHost : Grid
    {
        protected override AutomationPeer OnCreateAutomationPeer() { return new CanvasHostPeer(this); }
        private sealed class CanvasHostPeer : FrameworkElementAutomationPeer
        {
            public CanvasHostPeer(CanvasHost o) : base(o) { }
            protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Pane; }
            protected override string GetClassNameCore() { return "CanvasHost"; }
            protected override bool IsControlElementCore() { return true; }
            protected override bool IsContentElementCore() { return true; }
        }
    }
}
