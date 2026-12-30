// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HopCast
{
    // One device's frame: bezel, screen and the "waiting" cover. Used for the second device in Split View.
    public partial class PhoneFrame : UserControl
    {
        private Brush _outerBrush, _bezelBrush;
        private bool _idleShown = true;

        public PhoneFrame()
        {
            InitializeComponent();
        }

        public Image PreviewImage { get { return Preview; } }
        public UIElement FadeTarget { get { return FrameView; } }
        public double ShapeWidth { get { return ScreenHost.Width; } }
        public double ShapeHeight { get { return ScreenHost.Height; } }

        // The frame takes the picture's shape. Phones get a Dynamic Island and rounder corners; tablets (wider shape) get neither.
        public void ApplyShape(int w, int h, bool bezel, bool autoRotate)
        {
            if (_outerBrush == null) { _outerBrush = PhoneOuter.Background; _bezelBrush = PhoneBezel.Background; }
            int fw = autoRotate ? w : 996;
            int fh = autoRotate ? h : 2160;
            ScreenHost.Width = fw;
            ScreenHost.Height = fh;
            double shortSide = Math.Min(fw, fh);
            bool tablet = shortSide / Math.Max(fw, fh) > 0.6;
            double radius = shortSide * (tablet ? 0.05 : 0.135);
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
        }

        // The cover over the screen fades away when a picture arrives and back when it ends.
        public void SetIdle(bool show, string text)
        {
            if (IdleText.Text != text) IdleText.Text = text;
            if (show == _idleShown) return;
            _idleShown = show;
            if (show)
            {
                IdlePanel.Visibility = Visibility.Visible;
                IdlePanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(280)));
            }
            else
            {
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(360));
                fade.Completed += (s, e) => { if (!_idleShown) IdlePanel.Visibility = Visibility.Collapsed; };
                IdlePanel.BeginAnimation(UIElement.OpacityProperty, fade);
            }
        }
    }
}
