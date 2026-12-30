// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System.Text;
using System.Windows.Input;

namespace HopCast
{
    // Keyboard shortcuts: the list of actions, and turning a key press into text such as "Ctrl+Shift+R".
    internal static class KeyMap
    {
        public static readonly string[][] Actions =
        {
            new[] { "FullScreen", "Full screen" },
            new[] { "Screenshot", "Screenshot" },
            new[] { "Record", "Record / stop" },
            new[] { "SaveClip", "Save Clip" },
            new[] { "Disconnect", "Disconnect" },
            new[] { "Mute", "Mute / unmute" },
            new[] { "VolumeUp", "Volume up" },
            new[] { "VolumeDown", "Volume down" },
            new[] { "DelayEarlier", "Picture earlier (lip-sync)" },
            new[] { "DelayLater", "Picture later (lip-sync)" }
        };

        // null while only a modifier key (Ctrl, Shift...) is down: the real key has not been pressed yet.
        public static string Describe(ModifierKeys mods, Key key)
        {
            switch (key)
            {
                case Key.None:
                case Key.LeftCtrl: case Key.RightCtrl:
                case Key.LeftShift: case Key.RightShift:
                case Key.LeftAlt: case Key.RightAlt:
                case Key.LWin: case Key.RWin:
                case Key.System: case Key.ImeProcessed: case Key.DeadCharProcessed:
                    return null;
            }
            var sb = new StringBuilder();
            if ((mods & ModifierKeys.Control) != 0) sb.Append("Ctrl+");
            if ((mods & ModifierKeys.Alt) != 0) sb.Append("Alt+");
            if ((mods & ModifierKeys.Shift) != 0) sb.Append("Shift+");
            sb.Append(Name(key));
            return sb.ToString();
        }

        private static string Name(Key k)
        {
            switch (k)
            {
                case Key.OemOpenBrackets: return "[";
                case Key.OemCloseBrackets: return "]";
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.OemMinus: return "-";
                case Key.OemPlus: return "=";
                case Key.OemSemicolon: return ";";
                case Key.OemQuotes: return "'";
                case Key.OemQuestion: return "/";
                case Key.OemTilde: return "`";
                case Key.OemPipe: return "\\";
                case Key.Return: return "Enter";
                case Key.Prior: return "PageUp";
                case Key.Next: return "PageDown";
            }
            if (k >= Key.D0 && k <= Key.D9) return ((int)(k - Key.D0)).ToString();
            return k.ToString();
        }
    }
}
