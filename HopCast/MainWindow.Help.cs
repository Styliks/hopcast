// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace HopCast
{
    // The animated "How to connect" guide on the Help page. It runs only while that page is showing.
    public partial class MainWindow
    {
        private CancellationTokenSource _helpCts;
        private bool _helpWifi;

        private static readonly string[] CableText =
        {
            "Plug the cable into your iPhone and this laptop.",
            "On the iPhone, open Settings \u203A Personal Hotspot and turn on Allow Others to Join.",
            "Open Control Center and tap Screen Mirroring.",
            "Choose \u201CHopCast - Laptop\u201D. You are connected."
        };

        private static readonly string[] WifiText =
        {
            "Put your iPhone and this laptop on the same Wi-Fi.",
            "Open Control Center on the iPhone.",
            "Tap Screen Mirroring.",
            "Choose \u201CHopCast - Laptop\u201D. You are connected."
        };

        private void HelpTab_Checked(object sender, RoutedEventArgs e)
        {
            if (HelpTabCable == null || HelpTabWifi == null || HelpCaption == null) return;   // still loading
            _helpWifi = HelpTabWifi.IsChecked == true;
            if (_currentPage == PageHelp) StartHelp();
        }

        private void StartHelp()
        {
            StopHelp();
            _helpCts = new CancellationTokenSource();
            RunHelpLoop(_helpCts.Token);
        }

        private void StopHelp()
        {
            if (_helpCts != null)
            {
                _helpCts.Cancel();
                _helpCts = null;
            }
        }

        private async void RunHelpLoop(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested) await HelpCycle(token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Crash.Log(ex, "help animation"); }
        }

        private async Task HelpCycle(CancellationToken t)
        {
            ResetHelp();
            SetHelpStep(0);
            if (_helpWifi) WifiIn(); else CableIn();
            await Task.Delay(_helpWifi ? 2800 : 3000, t);

            SetHelpStep(1);
            if (_helpWifi)
            {
                Reveal(PhControl);
                await Task.Delay(2600, t);
            }
            else
            {
                Reveal(PhSettings);
                await Task.Delay(450, t);
                TapTo(470, 111);
                await Task.Delay(1000, t);
                TapPress();
                SwitchOn();
                await Task.Delay(1500, t);
                Conceal(PhSettings);
                Conceal(Tap);
                await Task.Delay(300, t);
            }

            SetHelpStep(2);
            if (!_helpWifi)
            {
                Reveal(PhControl);
                await Task.Delay(450, t);
            }
            TapTo(471, 93);
            await Task.Delay(950, t);
            TapPress();
            Highlight(MirrorTile, Color.FromRgb(0x4F, 0x83, 0xE8));
            PulseRing();
            await Task.Delay(1500, t);

            SetHelpStep(3);
            Conceal(PhControl);
            Reveal(PhList);
            await Task.Delay(450, t);
            TapTo(452, 133);
            await Task.Delay(950, t);
            TapPress();
            Highlight(ListRow, Color.FromRgb(0x4F, 0x83, 0xE8));
            await Task.Delay(800, t);
            Conceal(Tap);
            Reveal(LapMirror, 420);
            await Task.Delay(2600, t);

            foreach (UIElement el in new UIElement[] { PhList, LapMirror, HelpCable, HelpCableTip, HelpArc1, HelpArc2, HelpArc3, HelpArcDot })
                Conceal(el, 400);
            await Task.Delay(700, t);
        }

        // ---- small building blocks
        private static void Reveal(UIElement el, int ms = 260)
        {
            el.Visibility = Visibility.Visible;
            FadeTo(el, 1, ms);
        }

        private static void Conceal(UIElement el, int ms = 220)
        {
            FadeTo(el, 0, ms);
        }

        private static void SetOpacity(UIElement el, double value)
        {
            el.BeginAnimation(UIElement.OpacityProperty, null);
            el.Opacity = value;
        }

        private void ResetHelp()
        {
            foreach (UIElement el in new UIElement[] { PhSettings, PhControl, PhList, LapMirror, HelpCableTip, Tap, MirrorPulse, HelpArc1, HelpArc2, HelpArc3, HelpArcDot })
                SetOpacity(el, 0);
            HelpCable.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            HelpCable.StrokeDashOffset = 80;
            SetOpacity(HelpCable, _helpWifi ? 0 : 0.8);
            HelpWifi.Visibility = _helpWifi ? Visibility.Visible : Visibility.Collapsed;
            HotspotThumb.BeginAnimation(FrameworkElement.MarginProperty, null);
            HotspotThumb.Margin = new Thickness(2, 0, 0, 0);
            HotspotTrack.Background = new SolidColorBrush(Color.FromRgb(0x55, 0x58, 0x6A));
            MirrorTile.Background = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255));
            ListRow.Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
            TapMove.BeginAnimation(TranslateTransform.XProperty, null);
            TapMove.BeginAnimation(TranslateTransform.YProperty, null);
            TapMove.X = 520;
            TapMove.Y = 230;
            PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        private void SetHelpStep(int i)
        {
            string[] text = _helpWifi ? WifiText : CableText;
            if (HelpCaption.Text != text[i])
            {
                HelpCaption.Text = text[i];
                PulseText(HelpCaption);
            }
            Ellipse[] dots = { HelpDot1, HelpDot2, HelpDot3, HelpDot4 };
            for (int j = 0; j < dots.Length; j++)
                dots[j].SetResourceReference(Shape.FillProperty, j == i ? "AccentBlue" : "ToggleOff");
        }

        // The cable draws itself from the laptop to the phone, then its plug appears.
        private void CableIn()
        {
            HelpCable.BeginAnimation(Shape.StrokeDashOffsetProperty,
                new DoubleAnimation(80, 0, TimeSpan.FromMilliseconds(1400)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            HelpCableTip.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { BeginTime = TimeSpan.FromMilliseconds(1250) });
        }

        // Wi-Fi waves appear one after another.
        private void WifiIn()
        {
            UIElement[] parts = { HelpArcDot, HelpArc1, HelpArc2, HelpArc3 };
            for (int i = 0; i < parts.Length; i++)
                parts[i].BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(i * 300) });
        }

        // The "finger" glides to where the next tap happens.
        private void TapTo(double x, double y)
        {
            FadeTo(Tap, 1, 160);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            TapMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x - 11, TimeSpan.FromMilliseconds(700)) { EasingFunction = ease });
            TapMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y - 11, TimeSpan.FromMilliseconds(700)) { EasingFunction = ease });
        }

        private void TapPress()
        {
            Tap.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, 0.35, TimeSpan.FromMilliseconds(110)) { AutoReverse = true });
        }

        private void SwitchOn()
        {
            HotspotThumb.BeginAnimation(FrameworkElement.MarginProperty,
                new ThicknessAnimation(new Thickness(2, 0, 0, 0), new Thickness(13, 0, 0, 0), TimeSpan.FromMilliseconds(240))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            Highlight(HotspotTrack, Color.FromRgb(0x49, 0xBB, 0x65));
        }

        private static void Highlight(Border el, Color to)
        {
            SolidColorBrush brush = el.Background as SolidColorBrush;
            if (brush != null) brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(260)));
        }

        private void PulseRing()
        {
            TimeSpan dur = TimeSpan.FromMilliseconds(750);
            MirrorPulse.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.95, 0, dur) { RepeatBehavior = new RepeatBehavior(2) });
            var growX = new DoubleAnimation(1.0, 1.8, dur) { RepeatBehavior = new RepeatBehavior(2) };
            var growY = new DoubleAnimation(1.0, 1.8, dur) { RepeatBehavior = new RepeatBehavior(2) };
            PulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, growX);
            PulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, growY);
        }
    }
}
