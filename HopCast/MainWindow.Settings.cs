// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace HopCast
{
    public partial class MainWindow
    {
        // ---------------------------------------------------------------- settings page
        private void LoadSettingsIntoPage()
        {
            SetDeviceName.Text = _settings.DeviceName;
            SetAutoAccept.IsChecked = _settings.AutoAccept;
            SelectByTag(SetResolution, _settings.Resolution);
            SelectByTag(SetFrameRate, _settings.FrameRate.ToString());
            SetLowLatency.IsChecked = _settings.LowLatency;
            SelectByTag(SetTheme, _settings.Theme);
            SelectByTag(SetClipLength, _settings.ClipSeconds.ToString());
            SelectByTag(SetRecEncoder, _settings.RecordSoftware ? "software" : "auto");
            SetCoverTaskbar.IsChecked = _settings.CoverTaskbar;
            SetStartup.IsChecked = _settings.StartupAnimation;
            SetDevReports.IsChecked = _settings.DevReports;
            SetDevZoom.IsChecked = _settings.DevZoom;
            _pendingShortcuts = new Dictionary<string, string>(_settings.Shortcuts);
            _capturing = null;
            BuildShortcutRows();
            UpdateVolumeUi();
            SetDeveloper.IsChecked = _settings.DeveloperMode;
            SetDevScreenshot.IsChecked = _settings.DevScreenshot;
            SetDevRecord.IsChecked = _settings.DevRecord;
            SetDevSaveClip.IsChecked = _settings.DevSaveClip;
            SetDevControls.IsChecked = _settings.DevControls;
            DevSubPanel.Visibility = Vis(_settings.DeveloperMode);
            _videoDelay = _settings.LowLatency ? 0 : 40;
            PopulateAudioDevices();
        }

        private void PopulateAudioDevices()
        {
            SetAudioOutput.Items.Clear();
            SetAudioOutput.Items.Add(new ComboBoxItem { Content = "System default", Tag = "" });
            if (_engineOk)
            {
                foreach (SoundDevice d in Native.SoundDevices())
                    SetAudioOutput.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Id });
            }
            SelectByTag(SetAudioOutput, _settings.AudioDeviceId ?? "");
        }

        private static void SelectByTag(ComboBox cb, string tag)
        {
            foreach (object o in cb.Items)
            {
                ComboBoxItem item = o as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
                {
                    cb.SelectedItem = item;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        private static string TagOf(ComboBox cb)
        {
            ComboBoxItem item = cb.SelectedItem as ComboBoxItem;
            return item == null ? "" : (item.Tag as string ?? "");
        }

        private void SetDeveloper_Click(object sender, RoutedEventArgs e)
        {
            DevSubPanel.Visibility = Vis(SetDeveloper.IsChecked == true);
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            string name = SetDeviceName.Text.Trim();
            if (name.Length == 0)
            {
                SaveNote.Text = "The device name cannot be empty.";
                return;
            }
            AppSettings old = _settings.Clone();
            _settings.DeviceName = name;
            _settings.AutoAccept = SetAutoAccept.IsChecked == true;
            string res = TagOf(SetResolution);
            _settings.Resolution = res.Length == 0 ? "4K" : res;
            int fps;
            if (!int.TryParse(TagOf(SetFrameRate), out fps)) fps = 60;
            _settings.FrameRate = fps;
            _settings.LowLatency = SetLowLatency.IsChecked == true;
            _settings.AudioDeviceId = TagOf(SetAudioOutput);
            string theme = TagOf(SetTheme);
            _settings.Theme = theme.Length == 0 ? "Light" : theme;
            _settings.DeveloperMode = SetDeveloper.IsChecked == true;
            _settings.DevScreenshot = SetDevScreenshot.IsChecked == true;
            _settings.DevRecord = SetDevRecord.IsChecked == true;
            _settings.DevSaveClip = SetDevSaveClip.IsChecked == true;
            _settings.DevControls = SetDevControls.IsChecked == true;
            int clip;
            if (!int.TryParse(TagOf(SetClipLength), out clip)) clip = 30;
            _settings.ClipSeconds = clip;
            _settings.RecordSoftware = TagOf(SetRecEncoder) == "software";
            bool coverChanged = _settings.CoverTaskbar != (SetCoverTaskbar.IsChecked == true);
            _settings.CoverTaskbar = SetCoverTaskbar.IsChecked == true;
            _settings.StartupAnimation = SetStartup.IsChecked == true;
            _settings.DevReports = SetDevReports.IsChecked == true;
            _settings.DevZoom = SetDevZoom.IsChecked == true;
            _settings.Shortcuts = new Dictionary<string, string>(_pendingShortcuts);
            _settings.Save();
            if (coverChanged && WindowState == WindowState.Maximized && !_full)
            {
                WindowState = WindowState.Normal;   // maximize again so Windows asks for the new size
                WindowState = WindowState.Maximized;
            }

            ThemeManager.Apply(_settings.Theme);
            ApplyDeveloperVisibility();
            ApplyHowTo();
            ApplyBuffer();
            RefreshHistory();
            _videoDelay = _settings.LowLatency ? 0 : 40;
            if (_engineOk)
            {
                Native.hc_set_video_delay(_videoDelay);
                Native.hc_set_audio_device(_settings.AudioDeviceId ?? "");
            }
            bool receiverChanged = old.DeviceName != _settings.DeviceName || old.AutoAccept != _settings.AutoAccept
                                   || old.Resolution != _settings.Resolution || old.FrameRate != _settings.FrameRate;
            if (receiverChanged)
            {
                _wasConnected = false;
                RestartHost();
                SaveNote.Text = "Saved. The receiver restarted, so reconnect your iPhone.";
                ShowToast("Settings saved");
            }
            else
            {
                SaveNote.Text = "Saved.";
                ShowToast("Settings saved");
            }
        }

        // Auto-Rotate and Always on Top, on the Devices page.
        private void Dev_Toggle(object sender, RoutedEventArgs e)
        {
            _settings.AutoRotate = TogAutoRotate.IsChecked == true;
            _settings.AlwaysOnTop = TogPip.IsChecked == true;
            Topmost = _settings.AlwaysOnTop || _full;
            ApplyPhoneShape(_streamW, _streamH);
            if (_second != null) _second.SetBezel(!_full);
            RailAutoRotate.IsChecked = _settings.AutoRotate;
            RailPip.IsChecked = _settings.AlwaysOnTop;
            _settings.Save();
        }

        // ---------------------------------------------------------------- screenshot
        private static string CapturesFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "HopCast");
        }

        private void Shot_Click(object sender, RoutedEventArgs e)
        {
            if (!_engineOk || (_ui != UiState.Connected && _ui != UiState.Interrupted))
            {
                ShowToast("Nothing to capture yet. Connect an iPhone first.");
                return;
            }
            try
            {
                int w, h;
                int need = Native.hc_capture(null, 0, out w, out h);
                if (need <= 0) { ShowToast("Could not read the picture."); return; }
                byte[] buffer = new byte[need];
                int got = Native.hc_capture(buffer, need, out w, out h);
                if (got != need) { ShowToast("Could not read the picture."); return; }
                BitmapSource bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, buffer, w * 4);
                bmp.Freeze();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                Directory.CreateDirectory(CapturesFolder());
                string path = Path.Combine(CapturesFolder(), "HopCast " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".png");
                using (FileStream fs = File.Create(path)) encoder.Save(fs);
                _lastShotPath = path;
                var flash = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(220));
                ScreenHost.BeginAnimation(UIElement.OpacityProperty, flash);
                ShowToast("Screenshot saved. Click to show it.");
            }
            catch (Exception ex)
            {
                ShowToast("Screenshot failed: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- history
        private void RefreshHistory()
        {
            var rows = new List<HistoryRow>();
            List<HistoryEntry> list = HistoryStore.Load();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                HistoryEntry h = list[i];
                rows.Add(new HistoryRow
                {
                    Title = HistoryStore.FriendlyModel(h.Model) + "  \u2022  " + h.Connection,
                    Subtitle = HistoryStore.Duration(h.Seconds) + "  \u2022  " + h.Size,
                    When = h.Start.ToString("d MMM yyyy, HH:mm"),
                    Index = i,
                    Hint = (_settings.DeveloperMode && _settings.DevReports) ? (string.IsNullOrEmpty(h.Report) ? "No report for this one" : "View report \u203A") : ""
                });
            }
            HistoryList.ItemsSource = rows;
            HistoryEmpty.Visibility = Vis(rows.Count == 0);
        }

        // ---------------------------------------------------------------- session reports (Developer mode)
        private string BuildReport()
        {
            var sb = new StringBuilder();
            try
            {
                double secs = (DateTime.Now - _sessionStart).TotalSeconds;
                sb.AppendLine("HopCast session report");
                sb.AppendLine("Started    " + _sessionStart.ToString("d MMM yyyy, HH:mm:ss"));
                sb.AppendLine("Length     " + HistoryStore.Duration(secs));
                sb.AppendLine("iPhone     " + HistoryStore.FriendlyModel(_deviceModel) + (string.IsNullOrEmpty(_deviceModel) ? "" : " (" + _deviceModel + ")"));
                sb.AppendLine("Link       " + _connection);
                sb.AppendLine("Picture    " + _streamW + " x " + _streamH);
                sb.AppendLine("Settings   " + _settings.Resolution + ", " + _settings.FrameRate + " FPS, low latency " + (_settings.LowLatency ? "on" : "off") + ", volume " + _settings.Volume + "%");
                sb.AppendLine("GPU        " + Native.Str(Native.hc_gpu_name()));
                string encoder = Native.Str(Native.hc_rec_encoder());
                if (encoder.Length > 0) sb.AppendLine("Recorder   " + encoder);
                sb.AppendLine();
                sb.AppendLine("Engine");
                sb.AppendLine(Native.Str(Native.hc_summary()));
            }
            catch (Exception ex)
            {
                sb.AppendLine("(the engine report was not available: " + ex.Message + ")");
            }
            return sb.ToString();
        }

        private void HistoryRow_Click(object sender, MouseButtonEventArgs e)
        {
            if (!(_settings.DeveloperMode && _settings.DevReports)) return;
            FrameworkElement row = sender as FrameworkElement;
            if (row == null || !(row.Tag is int)) return;
            int index = (int)row.Tag;
            List<HistoryEntry> list = HistoryStore.Load();
            if (index < 0 || index >= list.Count) return;
            HistoryEntry h = list[index];
            ReportTitle.Text = HistoryStore.FriendlyModel(h.Model) + "  \u2022  " + h.Start.ToString("d MMM yyyy, HH:mm");
            ReportText.Text = string.IsNullOrEmpty(h.Report) ? "This session was recorded before reports existed." : h.Report;
            ReportText.ScrollToHome();
            ReportOverlay.Visibility = Visibility.Visible;
            ReportOverlay.Opacity = 0;
            FadeTo(ReportOverlay, 1, 200);
        }

        private void ReportCopy_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(ReportTitle.Text + "\r\n\r\n" + ReportText.Text); ShowToast("Report copied"); }
            catch (Exception) { ShowToast("Could not use the clipboard right now."); }
        }

        private void ReportClose_Click(object sender, RoutedEventArgs e)
        {
            FadeOutThen(ReportOverlay, 160, () => ReportOverlay.Visibility = Visibility.Collapsed);
        }

        // ---------------------------------------------------------------- keyboard shortcuts page
        private void BuildShortcutRows()
        {
            ShortcutList.Children.Clear();
            Style rowStyle = (Style)FindResource("SettingRow");
            Style labelStyle = (Style)FindResource("RowLabel");
            Style buttonStyle = (Style)FindResource("SecondaryButton");
            foreach (string[] action in KeyMap.Actions)
            {
                var border = new Border { Style = rowStyle, MinHeight = 50 };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = action[1], Style = labelStyle };
                string value;
                _pendingShortcuts.TryGetValue(action[0], out value);
                bool listening = _capturing == action[0];
                var button = new Button
                {
                    Style = buttonStyle,
                    MinWidth = 170,
                    Tag = action[0],
                    Margin = new Thickness(0, 7, 0, 7),
                    Content = listening ? "Press keys..." : (string.IsNullOrEmpty(value) ? "Not set" : value)
                };
                button.Click += Shortcut_Click;
                Grid.SetColumn(button, 1);
                grid.Children.Add(label);
                grid.Children.Add(button);
                border.Child = grid;
                ShortcutList.Children.Add(border);
            }
        }

        private void Shortcut_Click(object sender, RoutedEventArgs e)
        {
            Button b = sender as Button;
            if (b == null) return;
            _capturing = b.Tag as string;
            BuildShortcutRows();
        }

        private void ShortcutReset_Click(object sender, RoutedEventArgs e)
        {
            _pendingShortcuts = AppSettings.DefaultShortcuts();
            _capturing = null;
            BuildShortcutRows();
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            HistoryStore.Save(new List<HistoryEntry>());
            RefreshHistory();
        }

        private static string RecordingsFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "HopCast");
        }

        // Save Clip keeps the last seconds in memory, but only while the Developer switch for it is on.
        private void ApplyBuffer()
        {
            if (!_engineOk) return;
            Optional("recorder settings", () =>
            {
                Native.hc_rec_force_software(_settings.RecordSoftware ? 1 : 0);
                Native.hc_rec_buffer(_settings.DeveloperMode && _settings.DevSaveClip ? _settings.ClipSeconds : 0);
            });
        }

        private void OpenRecordings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(RecordingsFolder());
                Process.Start("explorer.exe", "\"" + RecordingsFolder() + "\"");
            }
            catch (Exception) { }
        }

        private void OpenCaptures_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(CapturesFolder());
                Process.Start("explorer.exe", "\"" + CapturesFolder() + "\"");
            }
            catch (Exception) { }
        }

        // ---------------------------------------------------------------- help
        private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            var sb = new StringBuilder();
            sb.AppendLine("HopCast " + AppInfo.Version + " alpha");
            sb.AppendLine("Windows: " + Environment.OSVersion.VersionString);
            sb.AppendLine("State: " + _ui + ", link: " + _connection + ", picture " + _streamW + "x" + _streamH);
            sb.AppendLine("Engine: " + (_engineOk ? "running on " + Native.Str(Native.hc_gpu_name()) : "NOT running"));
            sb.AppendLine("Receiver arguments: " + _settings.HostArguments(Port));
            sb.AppendLine("Developer mode: " + _settings.DeveloperMode + ", theme " + _settings.Theme + ", low latency " + _settings.LowLatency);
            sb.AppendLine();
            if (_engineOk) sb.AppendLine(Native.Str(Native.hc_summary()));
            try
            {
                string log = Path.Combine(AppSettings.Folder, "recorder.log");
                if (File.Exists(log))
                {
                    string[] lines = File.ReadAllLines(log);
                    sb.AppendLine("Recorder log (last lines):");
                    for (int i = Math.Max(0, lines.Length - 25); i < lines.Length; i++) sb.AppendLine("  " + lines[i]);
                    sb.AppendLine();
                }
            }
            catch (Exception) { }
            sb.AppendLine("Recent events:");
            foreach (string line in _log) sb.AppendLine("  " + line);
            try
            {
                Clipboard.SetText(sb.ToString());
                HelpNote.Text = "Copied. Paste it into a message to share.";
            }
            catch (Exception)
            {
                HelpNote.Text = "Could not use the clipboard right now. Try again.";
            }
        }
    }
}
