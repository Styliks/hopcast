// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace HopCast
{
    public partial class MainWindow
    {
        private bool _full, _exiting, _idleShown = true;
        private WindowState _prevState;
        private Rect _prevBounds;
        private Brush _outerBrush, _bezelBrush;
        private int _videoDelay;
        private string _lastShotPath = "";
        private UIElement _currentPage;
        private int _pageSwitchId;
        private bool _recording;
        private string _recPath = "";
        private DispatcherTimer _recTimer;

        // ---------------------------------------------------------------- native: cover the WHOLE monitor, taskbar included
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

        private const int WmGetMinMaxInfo = 0x0024;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            HwndSource source = PresentationSource.FromVisual(this) as HwndSource;
            Crash.Trace("window handle created");
            if (source != null) source.AddHook(WindowHook);
            try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/hopcast.ico")); }
            catch (Exception ex) { Crash.Log(ex, "window icon (not important)"); }
        }

        private IntPtr WindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo) FitMaximized(hwnd, lParam);
            return IntPtr.Zero;
        }

        // Without this a maximized window with a custom frame hangs over the screen edges and the taskbar hides its bottom.
        private void FitMaximized(IntPtr hwnd, IntPtr lParam)
        {
            MINMAXINFO mmi = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
            IntPtr monitor = MonitorFromWindow(hwnd, 2);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO();
                info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (GetMonitorInfo(monitor, ref info))
                {
                    RECT r = _settings.CoverTaskbar ? info.rcMonitor : info.rcWork;
                    mmi.ptMaxPosition.X = r.Left - info.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = r.Top - info.rcMonitor.Top;
                    mmi.ptMaxSize.X = r.Right - r.Left;
                    mmi.ptMaxSize.Y = r.Bottom - r.Top;
                }
            }
            Marshal.StructureToPtr(mmi, lParam, true);
        }

        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private const uint SwpFrameChanged = 0x0020, SwpShowWindow = 0x0040;

        private void InitVisualState()
        {
            NavHighlight.RenderTransform = new TranslateTransform(0, 0);
            Toast.RenderTransform = new TranslateTransform(0, 0);
            _currentPage = PageDevices;
            InitZoom();
            if (!_settings.StartupAnimation) SplashLayer.Visibility = Visibility.Collapsed;   // no flash of the splash when it is switched off
        }

        // ---------------------------------------------------------------- start-up animation
        private void BeginStartup()
        {
            if (!_settings.StartupAnimation || !SystemParameters.ClientAreaAnimation)
            {
                SplashLayer.Visibility = Visibility.Collapsed;
                StaggerIn(PageDevices);
                StartEngineAndHost();
                return;
            }
            PlaySplash();
        }

        // The logo tile hops in with a soft shadow, bounces once, the name fades in, then the app rises into place.
        // The engine starts underneath while the name is on screen.
        private async void PlaySplash()
        {
            try
            {
                var scale = new ScaleTransform(0.7, 0.7);
                var shift = new TranslateTransform(0, 0);
                var group = new TransformGroup();
                group.Children.Add(scale);
                group.Children.Add(shift);
                SplashLogo.RenderTransformOrigin = new Point(0.5, 0.5);
                SplashLogo.RenderTransform = group;
                SplashLogo.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.7, 1.0, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.7, 1.0, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } });

                var hop = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(380) };
                hop.KeyFrames.Add(new EasingDoubleKeyFrame(-56, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230)), new CubicEase { EasingMode = EasingMode.EaseOut }));
                hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(640)), new BounceEase { EasingMode = EasingMode.EaseOut, Bounces = 2, Bounciness = 3 }));
                shift.BeginAnimation(TranslateTransform.YProperty, hop);

                SplashShadow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 0.28, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(150) });
                var shadow = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(380) };
                shadow.KeyFrames.Add(new EasingDoubleKeyFrame(0.55, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230)), new CubicEase { EasingMode = EasingMode.EaseOut }));
                shadow.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(640)), new BounceEase { EasingMode = EasingMode.EaseOut, Bounces = 2, Bounciness = 3 }));
                SplashShadowScale.BeginAnimation(ScaleTransform.ScaleXProperty, shadow);

                SplashWord.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { BeginTime = TimeSpan.FromMilliseconds(700) });

                await Task.Delay(1000);
                StartEngineAndHost();
                await Task.Delay(550);
                if (_closing) return;
                StaggerIn(PageDevices);
                FadeOutThen(SplashLayer, 420, () => SplashLayer.Visibility = Visibility.Collapsed);
            }
            catch (Exception ex)
            {
                Crash.Log(ex, "startup animation");
                SplashLayer.Visibility = Visibility.Collapsed;
                StartEngineAndHost();
            }
        }

        // The dot beside the status text breathes while HopCast is waiting for something.
        private bool _dotBlinking;

        private void SetBlink(bool blink)
        {
            if (blink == _dotBlinking) return;
            _dotBlinking = blink;
            PillDot.BeginAnimation(UIElement.OpacityProperty, null);
            if (blink)
            {
                PillDot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, 0.2, TimeSpan.FromMilliseconds(800))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            }
            else
            {
                PillDot.Opacity = 1;
            }
        }

        // ---------------------------------------------------------------- the iPhone look
        // The screen takes the picture's shape; the bezel, metal edge, Dynamic Island and side buttons follow it.
        private void ApplyPhoneShape(int w, int h)
        {
            _streamW = w;
            _streamH = h;
            if (_outerBrush == null) { _outerBrush = PhoneOuter.Background; _bezelBrush = PhoneBezel.Background; }
            int fw = _settings.AutoRotate ? w : 996;      // Auto-Rotate off: the frame stays upright, the picture is fitted inside
            int fh = _settings.AutoRotate ? h : 2160;
            ScreenHost.Width = fw;
            ScreenHost.Height = fh;
            double shortSide = Math.Min(fw, fh);
            bool tablet = shortSide / Math.Max(fw, fh) > 0.6;   // an iPad: no Dynamic Island, squarer corners
            double radius = shortSide * (tablet ? 0.05 : 0.135);
            bool bezel = !_full;
            double bezelPad = bezel ? shortSide * (tablet ? 0.045 : 0.034) : 0;
            double edge = bezel ? shortSide * 0.010 : 0;
            ScreenHost.Clip = new RectangleGeometry(new Rect(0, 0, fw, fh), radius, radius);
            PhoneBezel.Padding = new Thickness(bezelPad);
            PhoneBezel.CornerRadius = new CornerRadius(radius + bezelPad);
            PhoneBezel.Background = bezel ? _bezelBrush : Brushes.Transparent;
            PhoneOuter.Padding = new Thickness(edge);
            PhoneOuter.CornerRadius = new CornerRadius(radius + bezelPad + edge);
            PhoneOuter.Background = bezel ? _outerBrush : Brushes.Transparent;

            bool portrait = fh >= fw;
            Island.Visibility = (bezel && !tablet) ? Visibility.Visible : Visibility.Collapsed;
            if (portrait)
            {
                Island.Width = shortSide * 0.321;
                Island.Height = shortSide * 0.094;
                Island.HorizontalAlignment = HorizontalAlignment.Center;
                Island.VerticalAlignment = VerticalAlignment.Top;
                Island.Margin = new Thickness(0, shortSide * 0.028, 0, 0);
            }
            else
            {
                Island.Width = shortSide * 0.094;
                Island.Height = shortSide * 0.321;
                Island.HorizontalAlignment = HorizontalAlignment.Left;
                Island.VerticalAlignment = VerticalAlignment.Center;
                Island.Margin = new Thickness(shortSide * 0.028, 0, 0, 0);
            }
            Island.CornerRadius = new CornerRadius(Math.Min(Island.Width, Island.Height) / 2);
            SideButtons.Visibility = (bezel && portrait && !tablet) ? Visibility.Visible : Visibility.Collapsed;
            UpdateSplitLayout();
        }

        // ---------------------------------------------------------------- animation helpers
        private static void FadeTo(UIElement el, double to, int ms)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            };
            el.BeginAnimation(UIElement.OpacityProperty, a);
        }

        private static void FadeOutThen(UIElement el, int ms, Action done)
        {
            var a = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            a.Completed += (s, e) => done();
            el.BeginAnimation(UIElement.OpacityProperty, a);
        }

        // Fade in while rising a few pixels: the signature move of the page transitions.
        private static void SlideIn(UIElement el, double fromY, int ms, int delayMs)
        {
            TranslateTransform tt = el.RenderTransform as TranslateTransform;
            if (tt == null || tt.IsFrozen)
            {
                tt = new TranslateTransform();
                el.RenderTransform = tt;
            }
            TimeSpan begin = TimeSpan.FromMilliseconds(delayMs);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.Y = fromY;
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(ms)) { BeginTime = begin, EasingFunction = ease });
            el.Opacity = 0;
            el.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Math.Max(120, ms - 60))) { BeginTime = begin, EasingFunction = ease });
        }

        // The blocks of a page arrive one after another, a few milliseconds apart.
        private void StaggerIn(UIElement page)
        {
            var items = new List<UIElement>();
            if (page == PageDevices)
            {
                items.Add(StateCard);
                items.Add(PerfCard);
                items.Add(Pill);
                items.Add(PhoneHostNormal);
                items.Add(ActionRow);
            }
            else if (page == PageHistory)
            {
                foreach (UIElement c in ((Panel)page).Children) items.Add(c);
            }
            else
            {
                ScrollViewer sv = page as ScrollViewer;
                Panel p = sv == null ? null : sv.Content as Panel;
                while (p != null && p.Children.Count == 1 && p.Children[0] is Panel) p = (Panel)p.Children[0];
                if (p != null) foreach (UIElement c in p.Children) items.Add(c);
            }
            int i = 0;
            foreach (UIElement el in items)
            {
                if (el.Visibility != Visibility.Visible) continue;
                SlideIn(el, 18, 380, Math.Min(i, 10) * 45);
                i++;
            }
        }

        // A short dip and recovery when a piece of text changes.
        private static void PulseText(UIElement el)
        {
            el.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private void ShowToast(string text)
        {
            ToastText.Text = text;
            Toast.IsHitTestVisible = true;
            TranslateTransform tt = Toast.RenderTransform as TranslateTransform;
            if (tt != null)
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            FadeTo(Toast, 1, 200);
            _toastHide.Stop();
            _toastHide.Start();
        }

        private static Visibility Vis(bool on)
        {
            return on ? Visibility.Visible : Visibility.Collapsed;
        }

        // The "waiting" cover over the phone's screen fades away when the picture arrives, and back when it ends.
        private void SetIdle(bool show)
        {
            if (show == _idleShown) return;
            _idleShown = show;
            if (show)
            {
                IdlePanel.Visibility = Visibility.Visible;
                FadeTo(IdlePanel, 1, 280);
            }
            else
            {
                FadeOutThen(IdlePanel, 360, () => { if (!_idleShown) IdlePanel.Visibility = Visibility.Collapsed; });
            }
        }

        // ---------------------------------------------------------------- navigation
        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageDevices == null || PageHistory == null || PageSettings == null || PageHelp == null || NavHighlight == null) return;   // still loading
            UIElement target = PageDevices;
            int index = 0;
            if (sender == NavHistory) { target = PageHistory; index = 1; }
            else if (sender == NavSettings) { target = PageSettings; index = 2; }
            else if (sender == NavHelp) { target = PageHelp; index = 3; }
            MoveNavHighlight(index);
            if (_currentPage == null) _currentPage = PageDevices;
            if (target == _currentPage) return;
            if (target == PageHistory) RefreshHistory();
            else if (target == PageSettings) { LoadSettingsIntoPage(); SaveNote.Text = ""; }
            else if (target == PageHelp) HelpNote.Text = "";
            SwitchTo(target);
        }

        // The highlight glides from one item to the next instead of jumping.
        private void MoveNavHighlight(int index)
        {
            TranslateTransform tt = NavHighlight.RenderTransform as TranslateTransform;
            if (tt == null) return;
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(index * 56.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        }

        // Old page fades out quickly, then the new page's blocks rise in one after another.
        private void SwitchTo(UIElement target)
        {
            UIElement from = _currentPage;
            _currentPage = target;
            int id = ++_pageSwitchId;
            FadeOutThen(from, 120, () =>
            {
                from.Visibility = Visibility.Collapsed;
                from.BeginAnimation(UIElement.OpacityProperty, null);
                from.Opacity = 1;
                if (from == PageHelp) StopHelp();
                if (id != _pageSwitchId) return;   // the user already moved on to another page
                target.BeginAnimation(UIElement.OpacityProperty, null);
                target.Opacity = 1;
                target.Visibility = Visibility.Visible;
                if (target == PageHelp) StartHelp();
                StaggerIn(target);
            });
        }

        // ---------------------------------------------------------------- window buttons
        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            UpdateRootMargin();
        }

        // A maximized window with a custom frame overhangs the screen by the sizing border: pull the content back in.
        private void UpdateRootMargin()
        {
            Root.Margin = new Thickness(0);   // the window itself now fits the screen exactly
        }

        // ---------------------------------------------------------------- full screen
        private void Full_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullscreen();
        }

        private void ToggleFullscreen()
        {
            if (_full) ExitFullscreen(); else EnterFullscreen();
        }

        private void EnterFullscreen()
        {
            if (_full || _exiting) return;
            _prevState = WindowState;
            _prevBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            PhoneHostNormal.Children.Remove(PhoneArea);   // both devices move together
            PhoneHostFull.Children.Add(PhoneArea);
            FullLayer.BeginAnimation(UIElement.OpacityProperty, null);
            FullLayer.Opacity = 0;
            FullLayer.Visibility = Visibility.Visible;
            Shell.Visibility = Visibility.Collapsed;
            _full = true;
            WindowChrome chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null) chrome.CaptionHeight = 0;
            ApplyPhoneShape(_streamW, _streamH);
            if (_second != null) _second.SetBezel(false);
            Root.Margin = new Thickness(0);
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            Topmost = true;
            CoverMonitor();   // the whole screen, taskbar included (a plain "maximized" window stops at the taskbar)
            FadeTo(FullLayer, 1, 280);
            ShowFullOverlays();
        }

        private void CoverMonitor()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            IntPtr monitor = MonitorFromWindow(hwnd, 2);   // the monitor the window is on
            var info = new MONITORINFO();
            info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(monitor, ref info))
                SetWindowPos(hwnd, HwndTopmost, info.rcMonitor.Left, info.rcMonitor.Top,
                             info.rcMonitor.Right - info.rcMonitor.Left, info.rcMonitor.Bottom - info.rcMonitor.Top,
                             SwpShowWindow | SwpFrameChanged);
        }

        private void ExitFullscreen(bool maximize = false)
        {
            if (!_full || _exiting) return;
            _exiting = true;
            FadeOutThen(FullLayer, 200, () =>
            {
                _full = false;
                ResetZoom();
                FullLayer.Visibility = Visibility.Collapsed;
                PhoneHostFull.Children.Remove(PhoneArea);
                PhoneHostNormal.Children.Add(PhoneArea);
                Shell.Visibility = Visibility.Visible;
                WindowChrome chrome = WindowChrome.GetWindowChrome(this);
                if (chrome != null) chrome.CaptionHeight = 40;
                Topmost = _settings.AlwaysOnTop;
                ResizeMode = ResizeMode.CanResize;
                WindowState = WindowState.Normal;
                Left = _prevBounds.Left;
                Top = _prevBounds.Top;
                Width = _prevBounds.Width;
                Height = _prevBounds.Height;
                if (maximize || _prevState == WindowState.Maximized) WindowState = WindowState.Maximized;
                ApplyPhoneShape(_streamW, _streamH);
                if (_second != null) _second.SetBezel(true);
                UpdateRootMargin();
                Shell.BeginAnimation(UIElement.OpacityProperty, null);
                Shell.Opacity = 0;
                FadeTo(Shell, 1, 280);
                _exiting = false;
            });
        }

        private void ShowFullOverlays()
        {
            FadeTo(FullBar, 1, 150);
            FadeTo(FullBack, 1, 150);
            _overlayHide.Stop();
            _overlayHide.Start();
        }

        private void Full_MouseMove(object sender, MouseEventArgs e)
        {
            if (_panning) PanTo(e);
            if (_full) ShowFullOverlays();
        }

        private void FullBack_Click(object sender, MouseButtonEventArgs e)
        {
            ExitFullscreen();
        }

        // ---------------------------------------------------------------- keys
        private string _capturing;
        private Dictionary<string, string> _pendingShortcuts = new Dictionary<string, string>();

        // While the Settings page is listening for a new shortcut, this takes the key press first.
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_capturing == null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { _capturing = null; BuildShortcutRows(); e.Handled = true; return; }
            if (key == Key.Back || key == Key.Delete) { _pendingShortcuts[_capturing] = ""; _capturing = null; BuildShortcutRows(); e.Handled = true; return; }
            string gesture = KeyMap.Describe(Keyboard.Modifiers, key);
            if (gesture == null) { e.Handled = true; return; }   // only Ctrl/Shift/Alt so far: wait for the real key
            foreach (string k in new List<string>(_pendingShortcuts.Keys))
                if (k != _capturing && _pendingShortcuts[k] == gesture) _pendingShortcuts[k] = "";   // a key can only do one thing
            _pendingShortcuts[_capturing] = gesture;
            _capturing = null;
            BuildShortcutRows();
            e.Handled = true;
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (_capturing != null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape && _full) { ExitFullscreen(); return; }
            string gesture = KeyMap.Describe(Keyboard.Modifiers, key);
            if (gesture == null) return;
            bool plain = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0;
            if (plain && e.OriginalSource is TextBox && !(key >= Key.F1 && key <= Key.F12)) return;   // typing a device name must not trigger shortcuts
            foreach (KeyValuePair<string, string> kv in _settings.Shortcuts)
            {
                if (kv.Value == gesture) { e.Handled = true; RunAction(kv.Key); return; }
            }
        }

        private void RunAction(string action)
        {
            switch (action)
            {
                case "FullScreen": ToggleFullscreen(); break;
                case "Screenshot": if (BtnShot.Visibility == Visibility.Visible) Shot_Click(null, null); break;
                case "Record": if (BtnRecord.Visibility == Visibility.Visible) Record_Click(null, null); break;
                case "SaveClip": if (BtnClip.Visibility == Visibility.Visible) Clip_Click(null, null); break;
                case "Disconnect": if (BtnDisconnect.IsEnabled) Disconnect_Click(null, null); break;
                case "Mute": ToggleSound(); break;
                case "VolumeUp": NudgeVolume(5); break;
                case "VolumeDown": NudgeVolume(-5); break;
                case "DelayEarlier": NudgeDelay(-10); break;
                case "DelayLater": NudgeDelay(10); break;
            }
        }

        // ---------------------------------------------------------------- HopCast's own volume
        private bool _uiLoading;

        private void UpdateVolumeUi()
        {
            _uiLoading = true;
            VolumeSlider.Value = _settings.Volume;
            RailVolume.Value = _settings.Volume;
            _uiLoading = false;
            RefreshVolumeLabels();
        }

        private void RefreshVolumeLabels()
        {
            VolumeText.Text = _settings.SoundOn ? _settings.Volume + "%" : "Muted";
            VolumeGlyph.Text = (_settings.SoundOn && _settings.Volume > 0) ? "\uE767" : "\uE74F";
            RailVolumeGlyph.Text = VolumeGlyph.Text;
            FullMute.Content = _settings.SoundOn ? "Mute" : "Unmute";
        }

        private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_uiLoading || VolumeText == null || _settings == null) return;
            _settings.Volume = (int)Math.Round(e.NewValue);
            if (_settings.Volume > 0 && !_settings.SoundOn)
            {
                _settings.SoundOn = true;
                Optional("sound", () => Native.hc_set_audio(1));
            }
            Optional("volume", () => Native.hc_set_volume(_settings.Volume));
            RefreshVolumeLabels();
            _uiLoading = true;   // keep the two volume sliders (card and side panel) in step
            if (!ReferenceEquals(sender, VolumeSlider)) VolumeSlider.Value = _settings.Volume;
            if (!ReferenceEquals(sender, RailVolume)) RailVolume.Value = _settings.Volume;
            _uiLoading = false;
        }

        private void Mute_Click(object sender, RoutedEventArgs e)
        {
            ToggleSound();
        }

        private void NudgeVolume(int delta)
        {
            _settings.Volume = Math.Max(0, Math.Min(100, _settings.Volume + delta));
            Optional("volume", () => Native.hc_set_volume(_settings.Volume));
            UpdateVolumeUi();
            ShowToast("Volume " + _settings.Volume + "%");
        }

        private void ToggleSound()
        {
            _settings.SoundOn = !_settings.SoundOn;
            if (_engineOk) Native.hc_set_audio(_settings.SoundOn ? 1 : 0);
            ShowToast(_settings.SoundOn ? "Sound on" : "Sound off");
            UpdateVolumeUi();
        }

        // [ and ] shift the picture later/earlier by 10 ms so it lines up with the sound.
        private void NudgeDelay(int deltaMs)
        {
            _videoDelay = Math.Max(0, Math.Min(150, _videoDelay + deltaMs));
            if (_engineOk) Native.hc_set_video_delay(_videoDelay);
            ShowToast("Video delay " + _videoDelay + " ms");
        }

        // ---------------------------------------------------------------- buttons on the Devices page
        private void Disconnect_Click(object sender, RoutedEventArgs e)
        {
            if (_recording) StopRecording(false);
            _wasConnected = false;
            RestartHost();                       // dropping the receiver ends the iPhone's mirroring
            ShowState(UiState.Disconnected, "");
            _afterDisconnect.Stop();
            _afterDisconnect.Start();
            ShowToast("Disconnected");
        }

        private void PinCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_pinFor == 2 && _second != null) _second.Disconnect(); else RestartHost();
        }

        private void Toast_Click(object sender, MouseButtonEventArgs e)
        {
            if (!string.IsNullOrEmpty(_lastShotPath) && File.Exists(_lastShotPath))
                Process.Start("explorer.exe", "/select,\"" + _lastShotPath + "\"");
        }

        // ---------------------------------------------------------------- Record
        private bool Streaming()
        {
            return _engineOk && (_ui == UiState.Connected || _ui == UiState.Interrupted);
        }

        private static string FormatClock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0:00}:{1:00}", t.Minutes, t.Seconds);
        }

        private void InitRecTimer()
        {
            _recTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _recTimer.Tick += (s, a) =>
            {
                if (!_recording) return;
                if (Native.hc_rec_active() == 0) { StopRecording(true); return; }   // the encoder stopped by itself
                UpdateRecButtons();
            };
        }

        private void Record_Click(object sender, RoutedEventArgs e)
        {
            if (_recording) { StopRecording(false); return; }
            if (!Streaming()) { ShowToast("Connect an iPhone first."); return; }
            try
            {
                Directory.CreateDirectory(RecordingsFolder());
                string path = Path.Combine(RecordingsFolder(), "HopCast " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".mp4");
                if (Native.hc_rec_start(path) == 0)
                {
                    ShowToast("Could not start recording. " + Native.Str(Native.hc_rec_error()));
                    return;
                }
                _recording = true;
                _recPath = path;
                _recTimer.Start();
                UpdateRecButtons();
                ShowToast("Recording started");
            }
            catch (Exception ex)
            {
                ShowToast("Could not start recording: " + ex.Message);
            }
        }

        private async void StopRecording(bool automatic)
        {
            if (!_recording) return;
            _recording = false;
            _recTimer.Stop();
            double seconds = 0;
            try
            {
                UpdateRecButtons();
                seconds = await Task.Run(() => Native.hc_rec_stop());
            }
            catch (Exception ex)
            {
                Crash.Log(ex, "stop recording");
                ShowToast("Could not finish the recording: " + ex.Message);
                return;
            }
            if (seconds >= 0.3 && File.Exists(_recPath))
            {
                _lastShotPath = _recPath;
                string note = Native.Str(Native.hc_rec_error()).Contains("crash-safe") ? " It was kept in a basic format." : "";
                ShowToast((automatic ? "The connection ended. " : "") + "Recording saved (" + FormatClock(seconds) + ")." + note + " Click to show it.");
            }
            else
            {
                string why = Native.Str(Native.hc_rec_error());
                ShowToast("Nothing was recorded." + (string.IsNullOrEmpty(why) ? "" : " " + why));
            }
        }

        // The Record button shows the running time and turns red while recording.
        private void UpdateRecButtons()
        {
            string label = _recording ? "Stop " + FormatClock(Native.hc_rec_seconds()) : "Record";
            BtnRecord.Content = label;
            BtnRecord.Tag = _recording ? "\uE71A" : "\uE7C8";
            BtnRecord.SetResourceReference(Control.ForegroundProperty, _recording ? "Danger" : "ButtonFg");
            FullRecord.Content = _recording ? label : "Record";
        }

        // ---------------------------------------------------------------- Save Clip
        private async void Clip_Click(object sender, RoutedEventArgs e)
        {
            if (!Streaming()) { ShowToast("Connect an iPhone first."); return; }
            try
            {
                Directory.CreateDirectory(RecordingsFolder());
                string path = Path.Combine(RecordingsFolder(), "HopCast Clip " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".mp4");
                int length = _settings.ClipSeconds;
                ShowToast("Saving the last " + length + " seconds...");
                double seconds = await Task.Run(() => Native.hc_clip_save(path, length));
                if (seconds >= 0.3 && File.Exists(path))
                {
                    _lastShotPath = path;
                    ShowToast("Clip saved (" + FormatClock(seconds) + "). Click to show it.");
                }
                else
                {
                    string why = Native.Str(Native.hc_rec_error());
                    ShowToast(string.IsNullOrEmpty(why) ? "Nothing to save yet. Keep mirroring for a few seconds." : "Could not save the clip: " + why);
                }
            }
            catch (Exception ex)
            {
                ShowToast("Could not save the clip: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- what the Developer switches reveal
        private void ApplyDeveloperVisibility()
        {
            bool dev = _settings.DeveloperMode;
            BtnShot.Visibility = Vis(dev && _settings.DevScreenshot);
            FullShot.Visibility = BtnShot.Visibility;
            BtnRecord.Visibility = Vis(dev && _settings.DevRecord);
            FullRecord.Visibility = BtnRecord.Visibility;
            BtnClip.Visibility = Vis(dev && _settings.DevSaveClip);
            FullClip.Visibility = BtnClip.Visibility;
            DevControls.Visibility = Vis(dev && _settings.DevControls);
            PerfCard.Visibility = _splitOn ? Visibility.Collapsed : DevControls.Visibility;
            SplitPlus.Visibility = Vis(dev && _settings.DevControls && !_splitOn);   // two devices is the limit for now
            FullZoomOut.Visibility = Vis(dev && _settings.DevZoom);
            FullZoomIn.Visibility = FullZoomOut.Visibility;
            FullZoomFit.Visibility = FullZoomOut.Visibility;
            if (!(dev && _settings.DevControls) && _splitOn) SetSplit(false);
            TogAutoRotate.IsChecked = _settings.AutoRotate;
            TogPip.IsChecked = _settings.AlwaysOnTop;
            RailAutoRotate.IsChecked = _settings.AutoRotate;
            RailPip.IsChecked = _settings.AlwaysOnTop;
        }

        private void ApplyHowTo()
        {
            HowTo.Text = "1. Connect to the same Wi-Fi.\n2. Open Control Center on iPhone.\n3. Tap \u201CScreen Mirroring\u201D\n4. Select \u201C"
                         + _settings.DeviceName + "\u201D" + (_splitOn ? "\n5. Second device: choose \u201C" + _settings.DeviceName + " 2\u201D" : "");
        }
    }
}
