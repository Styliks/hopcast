// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.IO;
using System.Windows;

namespace HopCast
{
    // Keeps a trace of startup and records any crash, so a failure is never silent.
    //   %LOCALAPPDATA%\HopCast\startup.log   every step the app reached (the last line shows where it stopped)
    //   %LOCALAPPDATA%\HopCast\crash.log     the full error text
    internal static class Crash
    {
        private static DateTime _lastBox = DateTime.MinValue;
        private static readonly object Gate = new object();

        public static string TracePath { get { return Path.Combine(AppSettings.Folder, "startup.log"); } }
        public static string LogPath { get { return Path.Combine(AppSettings.Folder, "crash.log"); } }

        public static void Trace(string step)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(AppSettings.Folder);
                    FileInfo fi = new FileInfo(TracePath);
                    if (fi.Exists && fi.Length > 200000) fi.Delete();
                    File.AppendAllText(TracePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + step + "\r\n");
                }
                catch (Exception) { }
            }
        }

        public static void Log(Exception ex, string where)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(AppSettings.Folder);
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + where + "\r\n" + (ex == null ? "(no details)" : ex.ToString()) + "\r\n\r\n");
                }
                catch (Exception) { }
            }
        }

        // Writes the log and tells the person, at most once every few seconds.
        public static void Report(Exception ex, string where)
        {
            Log(ex, where);
            Trace("ERROR " + where + ": " + (ex == null ? "unknown" : ex.GetType().Name + " - " + ex.Message));
            if ((DateTime.Now - _lastBox).TotalSeconds < 5) return;
            _lastBox = DateTime.Now;
            try
            {
                MessageBox.Show("HopCast hit a problem " + where + ".\n\n" +
                                (ex == null ? "Unknown error." : ex.GetType().Name + ": " + ex.Message) +
                                "\n\nThe details were saved to:\n" + LogPath,
                                "HopCast", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception) { }
        }
    }
}
