// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace HopCast
{
    internal sealed class HistoryEntry
    {
        public DateTime Start { get; set; }
        public double Seconds { get; set; }
        public string Model { get; set; } = "";
        public string Connection { get; set; } = "";
        public string Size { get; set; } = "";
        public string Report { get; set; } = "";   // the technical report of the session (shown in Developer mode)
    }

    internal sealed class HistoryRow
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string When { get; set; }
        public int Index { get; set; }
        public string Hint { get; set; }
    }

    internal static class HistoryStore
    {
        private static string FilePath
        {
            get { return Path.Combine(AppSettings.Folder, "history.json"); }
        }

        public static List<HistoryEntry> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var list = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(FilePath));
                    if (list != null) return list;
                }
            }
            catch (Exception) { }
            return new List<HistoryEntry>();
        }

        public static void Save(List<HistoryEntry> list)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                if (list.Count > 200) list = list.GetRange(list.Count - 200, 200);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception) { }
        }

        // Marketing names for the models we are sure about; anything else shows its model code.
        public static string FriendlyModel(string code)
        {
            switch (code)
            {
                case "iPhone14,7": return "iPhone 14";
                case "iPhone14,8": return "iPhone 14 Plus";
                case "iPhone15,2": return "iPhone 14 Pro";
                case "iPhone15,3": return "iPhone 14 Pro Max";
                case "iPhone15,4": return "iPhone 15";
                case "iPhone15,5": return "iPhone 15 Plus";
                case "iPhone16,1": return "iPhone 15 Pro";
                case "iPhone16,2": return "iPhone 15 Pro Max";
                case "iPhone17,1": return "iPhone 16 Pro";
                case "iPhone17,2": return "iPhone 16 Pro Max";
                case "iPhone17,3": return "iPhone 16";
                case "iPhone17,4": return "iPhone 16 Plus";
                default:
                    if (code != null && code.StartsWith("iPad")) return "iPad";
                    return string.IsNullOrEmpty(code) ? "iPhone" : code;
            }
        }

        public static string Duration(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            if (t.TotalHours >= 1) return (int)t.TotalHours + " h " + t.Minutes + " min";
            if (t.TotalMinutes >= 1) return t.Minutes + " min " + t.Seconds + " s";
            return t.Seconds + " s";
        }
    }
}
