// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Windows;
using System.Windows.Controls;

namespace HopCast
{
    // Split View: a second device (an iPhone or iPad) next to the first.
    public partial class MainWindow
    {
        private SecondPhone _second;
        private bool _splitOn;
        private int _pinFor = 1;
        private Panel _pillHome;   // where the first device's status line lives when Split View is off

        private void Split_Click(object sender, RoutedEventArgs e)
        {
            SetSplit(!_splitOn);
        }

        private void Split_Toggle(object sender, RoutedEventArgs e)
        {
            SetSplit(TogSplit.IsChecked == true);
        }

        private void SetSplit(bool on)
        {
            if (on == _splitOn) return;
            _splitOn = on;
            TogSplit.IsChecked = on;
            RailSplit.IsChecked = on;
            try
            {
                Phone2Host.Visibility = Vis(on);
                MovePill(on);
                if (on)
                {
                    if (_second == null)
                        _second = new SecondPhone(Dispatcher, _settings, Frame2, Pill2Text, Pill2Dot, ShowToast, ShowPinForSecond, HidePin);
                    _second.LayoutChanged = UpdateSplitLayout;
                    _second.SetBezel(!_full);
                    _second.StartReceiver();
                    UpdateMute2Glyph();
                    SlideIn(Phone2Host, 14, 340, 0);
                }
                else if (_second != null)
                {
                    _second.StopReceiver();
                }
            }
            catch (Exception ex)
            {
                Crash.Log(ex, "split view");
                ShowToast("Split View could not start: " + ex.Message);
            }
            UpdateSplitLayout();
            UpdateSplitButtons();
            ApplyDeveloperVisibility();
            ApplyHowTo();
            ShowToast(on ? "Split View on. On the second device choose \u201C" + _settings.DeviceName + " 2\u201D" : "Split View off");
        }

        private void Mute2_Click(object sender, RoutedEventArgs e)
        {
            if (_second == null) return;
            bool muted = _second.ToggleMute();
            UpdateMute2Glyph();
            ShowToast(muted ? "Second device muted" : "Second device sound on");
        }

        private void UpdateMute2Glyph()
        {
            Mute2Glyph.Text = (_second != null && !_second.Muted) ? "\uE767" : "\uE74F";
        }

        private void Disc2_Click(object sender, RoutedEventArgs e)
        {
            if (_second != null) _second.Disconnect();
        }

        private void ShowPinForSecond(string pin)
        {
            _pinFor = 2;
            PinTitle.Text = "Enter this code on the second device";
            PinText.Text = pin;
            PinOverlay.Visibility = Visibility.Visible;
        }

        private void HidePin()
        {
            PinOverlay.Visibility = Visibility.Collapsed;
        }

        // ---- one device's kind, from its model code
        private static string KindOf(string model)
        {
            return (model != null && model.StartsWith("iPad")) ? "iPad" : "iPhone";
        }

        // In Split View each device has its own status line centred above its own screen.
        private void MovePill(bool intoDevice1)
        {
            if (_pillHome == null) _pillHome = Pill.Parent as Panel;
            Panel from = Pill.Parent as Panel;
            if (from != null) from.Children.Remove(Pill);
            if (intoDevice1)
            {
                Phone1Host.Children.Add(Pill);
                Grid.SetRow(Pill, 0);
                Grid.SetColumn(Pill, 0);
                Pill.Margin = new Thickness(0, 0, 0, 12);
            }
            else if (_pillHome != null)
            {
                _pillHome.Children.Add(Pill);
                Grid.SetRow(Pill, 0);
                Grid.SetColumn(Pill, 1);
                Pill.Margin = new Thickness(0, 0, 0, 16);
            }
        }

        private void PhoneArea_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateSplitLayout();
        }

        private static double RatioOf(double w, double h)
        {
            return h <= 0 ? 0.46 : w / h;
        }

        private static bool IsTablet(double w, double h)
        {
            return h > 0 && Math.Min(w, h) / Math.Max(w, h) > 0.6;
        }

        // Sizes the two devices by their real shapes (an iPad is wider, so it gets more room and ends up bigger than the phone),
        // and moves the Connected card out of the way.
        private void UpdateSplitLayout()
        {
            if (PhoneArea == null || ContentGrid == null) return;
            if (!_splitOn || _second == null)
            {
                PhoneArea.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                PhoneArea.ColumnDefinitions[1].Width = new GridLength(0);
                PhoneView.Margin = new Thickness(0);
                PillText.MaxWidth = double.PositiveInfinity;
                ContentGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                ContentGrid.ColumnDefinitions[1].Width = new GridLength(1.1, GridUnitType.Star);
                StateCard.Width = 410;
                PerfCard.Width = 410;
                StateCard.Visibility = Visibility.Visible;
                SplitRail.Visibility = Visibility.Collapsed;
                PerfCard.Visibility = Vis(_settings.DeveloperMode && _settings.DevControls);
                return;
            }
            double w1 = ScreenHost.Width, h1 = ScreenHost.Height, w2 = Frame2.ShapeWidth, h2 = Frame2.ShapeHeight;
            bool t1 = IsTablet(w1, h1), t2 = IsTablet(w2, h2);
            double small = _full ? 0.80 : 0.84;                  // next to an iPad, the phone is drawn a little smaller
            double f1 = (t2 && !t1) ? small : 1.0;
            double f2 = (t1 && !t2) ? small : 1.0;
            PhoneArea.ColumnDefinitions[0].Width = new GridLength(RatioOf(w1, h1) * f1, GridUnitType.Star);
            PhoneArea.ColumnDefinitions[1].Width = new GridLength(RatioOf(w2, h2) * f2, GridUnitType.Star);
            double m1 = Math.Max(0, Phone1Host.RowDefinitions[1].ActualHeight * (1 - f1) / 2);
            double m2 = Math.Max(0, Phone2Host.RowDefinitions[1].ActualHeight * (1 - f2) / 2);
            PhoneView.Margin = new Thickness(0, m1, 0, m1);
            Frame2.Margin = new Thickness(0, m2, 0, m2);
            PillText.MaxWidth = Math.Max(110, Phone1Host.ActualWidth - 60);
            Pill2Text.MaxWidth = Math.Max(90, Phone2Host.ActualWidth - 130);
            // the Connected card makes way for a slim side panel with a fixed width, so nothing can ever be covered
            ContentGrid.ColumnDefinitions[0].Width = new GridLength(236);
            ContentGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            StateCard.Visibility = Visibility.Collapsed;
            PerfCard.Visibility = Visibility.Collapsed;
            SplitRail.Visibility = Visibility.Visible;
        }

        // Each device gets its own, clearly named Disconnect button.
        private void UpdateSplitButtons()
        {
            bool split = _splitOn && _second != null;
            BtnDisconnect2.Visibility = Vis(split);
            FullDisc2.Visibility = Vis(split);
            if (!split)
            {
                BtnDisconnect.Content = "Disconnect";
                FullDisc1.Content = "Disconnect";
                BtnDisconnect.Width = 96;
                return;
            }
            RailDeviceName.Text = KindOf(_deviceModel);
            RailDot.Fill = PillDot.Fill;
            RailStatus.Text = StatusWord(_ui);
            string k1 = KindOf(_deviceModel), k2 = _second.Kind;
            bool same = k1 == k2;
            string l1 = same ? "Disconnect 1" : "Disconnect " + k1;
            string l2 = same ? "Disconnect 2" : "Disconnect " + k2;
            BtnDisconnect.Content = l1;
            FullDisc1.Content = l1;
            BtnDisconnect2.Content = l2;
            FullDisc2.Content = l2;
            BtnDisconnect.Width = 122;
            BtnDisconnect2.Width = 122;
            BtnDisconnect2.IsEnabled = _second.IsActive;
            FullDisc2.IsEnabled = _second.IsActive;
        }

        private static string StatusWord(UiState state)
        {
            switch (state)
            {
                case UiState.Connected: return "Connected";
                case UiState.Interrupted: return "Interrupted";
                case UiState.Detected:
                case UiState.Connecting: return "Connecting";
                case UiState.Disconnected: return "Disconnected";
                case UiState.Error: return "Problem";
                default: return "Waiting";
            }
        }

        // ---- the side panel
        private void Rail_Toggle(object sender, RoutedEventArgs e)
        {
            TogAutoRotate.IsChecked = RailAutoRotate.IsChecked;
            TogPip.IsChecked = RailPip.IsChecked;
            Dev_Toggle(sender, e);
        }

        private void Rail_Split(object sender, RoutedEventArgs e)
        {
            SetSplit(RailSplit.IsChecked == true);
        }

        private void RailPerf_Click(object sender, RoutedEventArgs e)
        {
            PerfPopup.IsOpen = true;
        }
    }
}