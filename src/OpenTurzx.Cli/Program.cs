// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Cli;

public static class Program
{
    public static int Main(string[] args) => OtconvApp.Run(args, Console.Out, Console.Error);
}
