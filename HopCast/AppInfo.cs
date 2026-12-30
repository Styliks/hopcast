// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Reflection;

namespace HopCast
{
    // The version number comes from <Version> in HopCast.csproj, so it can never go out of date on screen.
    public static class AppInfo
    {
        public const string Repo = "https://github.com/Styliks/hopcast";

        public static string Version
        {
            get
            {
                System.Version v = Assembly.GetExecutingAssembly().GetName().Version;
                return v == null ? "?" : v.Major + "." + v.Minor + "." + v.Build;
            }
        }
    }
}
