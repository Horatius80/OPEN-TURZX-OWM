// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Windows.Markup;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>XAML lang-key lookup {l:T key}; replaces the original Loc markup extension via the DialogHelper.T seam.</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class TExtension : MarkupExtension
    {
        public string Key { get; set; }
        public TExtension() { }
        public TExtension(string key) { Key = key; }
        public override object ProvideValue(IServiceProvider serviceProvider) { return DialogHelper.T(Key ?? ""); }
    }
}
