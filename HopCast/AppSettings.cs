// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace HopCast
{
    internal sealed class AppSettings
    {
        // General
        public string DeviceName { get; set; } = "HopCast - Laptop";
        public bool AutoAccept { get; set; } = true;
        // Display & streaming
        public string Resolution { get; set; } = "4K";      // "4K" or "1080p": the size we tell the iPhone it may use
        public int FrameRate { get; set; } = 60;            // 30 or 60
        public bool LowLatency { get; set; } = true;
        // Audio
        public string AudioDeviceId { get; set; } = "";     // empty = the Windows default
        public bool SoundOn { get; set; } = true;
        // Look
        public string Theme { get; set; } = "Light";        // Light, Dark or System
        // Developer mode: extra buttons and controls
        public bool DeveloperMode { get; set; } = false;
        public bool DevScreenshot { get; set; } = true;
        public bool DevRecord { get; set; } = true;
        public bool DevSaveClip { get; set; } = true;
        public bool DevControls { get; set; } = true;
        public int ClipSeconds { get; set; } = 30;
        public bool RecordSoftware { get; set; } = false;
        public bool StartupAnimation { get; set; } = true; // the bunny hops in when the app opens
        public bool DevReports { get; set; } = true;
        public bool DevZoom { get; set; } = true;          // magnifier in full screen       // History: click a session to see its report
        public int Volume { get; set; } = 100;             // HopCast's own volume, 0..100
        public Dictionary<string, string> Shortcuts { get; set; } = DefaultShortcuts();   // true: always encode on the CPU (most compatible)
        public bool CoverTaskbar { get; set; } = false;     // true: a maximized window also covers the taskbar          // how much Save Clip keeps
        // remembered between runs
        public bool AutoRotate { get; set; } = true;
        public bool AlwaysOnTop { get; set; } = false;

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HopCast"); }
        }

        private static string FilePath
        {
            get { return Path.Combine(Folder, "settings.json"); }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    AppSettings s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null) { s.EnsureShortcuts(); return s; }
                }
            }
            catch (Exception) { }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception) { }
        }

        public AppSettings Clone()
        {
            AppSettings c = (AppSettings)MemberwiseClone();
            c.Shortcuts = new Dictionary<string, string>(Shortcuts);
            return c;
        }

        // The actions that can have a key, with their default keys.
        public static Dictionary<string, string> DefaultShortcuts()
        {
            return new Dictionary<string, string>
            {
                { "FullScreen", "F11" }, { "Screenshot", "Ctrl+Shift+S" }, { "Record", "Ctrl+Shift+R" }, { "SaveClip", "Ctrl+Shift+C" },
                { "Disconnect", "Ctrl+Shift+D" }, { "Mute", "M" }, { "VolumeUp", "Ctrl+Up" }, { "VolumeDown", "Ctrl+Down" },
                { "DelayEarlier", "[" }, { "DelayLater", "]" }
            };
        }

        public void EnsureShortcuts()
        {
            if (Shortcuts == null) Shortcuts = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> d in DefaultShortcuts())
                if (!Shortcuts.ContainsKey(d.Key)) Shortcuts[d.Key] = d.Value;
        }

        // The command line for the AirPlay receiver that these settings mean.
        public string HostArguments(int port)
        {
            return HostArguments(port, 1);
        }

        // device 2 is the second receiver of Split View: its own name and its own address, so the iPhone sees two separate devices
        public string HostArguments(int port, int device)
        {
            string args = "-n \"" + DeviceName.Replace("\"", "") + (device == 2 ? " 2" : "") + "\" -nh -h265 -fps " + FrameRate;
            args += Resolution == "1080p" ? " -s 1920x1080" : " -s 3840x2160";
            if (!AutoAccept) args += " -pin";
            if (device == 2) args += " -m 02:48:6F:70:43:02";
            args += " -vout " + port;
            return args;
        }
    }
}
