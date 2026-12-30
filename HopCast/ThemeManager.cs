// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Windows;
using Microsoft.Win32;

namespace HopCast
{
    internal static class ThemeManager
    {
        public static bool IsLight(string theme)
        {
            if (theme == "Light") return true;
            if (theme == "Dark" || theme == "Midnight") return false;
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return !(v is int) || (int)v != 0;
            }
            catch (Exception) { return true; }
        }

        // Swaps the colour dictionary; every DynamicResource in the app follows at once.
        public static void Apply(string theme)
        {
            string file = theme == "Midnight" ? "Themes/Midnight.xaml" : (IsLight(theme) ? "Themes/Light.xaml" : "Themes/Dark.xaml");
            Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri(file, UriKind.Relative) };
        }
    }
}
