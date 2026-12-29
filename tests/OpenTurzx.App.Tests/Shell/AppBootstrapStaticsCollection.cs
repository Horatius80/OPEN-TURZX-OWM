// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using Xunit;

namespace OpenTurzx.App.Tests.Shell;

/// <summary>Serializes classes that touch static bootstrap state among themselves (parallel with other collections).</summary>
[CollectionDefinition("AppBootstrapStatics")]
public sealed class AppBootstrapStaticsCollection
{
}
